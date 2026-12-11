// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 154 — invariant E-1 on the re-file path: a re-file of an email communication
//     that moves one of its own ownership-parent lookups re-files every email document of it to the communication's filing
//     (EmailDocumentFilingMirror, run by RecordOwnershipResolver.ReparentAsync), with the caller check before the write (M5),
//     the bounded re-align and the retry marker (M3, uac-r2 marker conditions 3 and 4).
//
// Doubles are module boundaries only (ADR-038 §4): the REAL RecordOwnershipResolver (the mirror resolved from a scope of its
// own, as the host composes it) over OwnershipDirectory, the REAL task 159 document re-file core, and the REAL
// SecureChildReconciler and CoreAncestorRestamper over task 148's worlds, as DocumentRefileCoreTests composes them.

using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingMirrorTests
{
    private static readonly Guid Communication = Guid.Parse("15415415-0000-4000-8000-000000000001");
    private static readonly Guid OldMatter = Guid.Parse("15415415-0000-4000-8000-000000000002");
    private static readonly Guid NewMatter = Guid.Parse("15415415-0000-4000-8000-000000000003");
    private static readonly Guid OtherUnitMatter = Guid.Parse("15415415-0000-4000-8000-000000000004");
    private static readonly Guid Project = Guid.Parse("15415415-0000-4000-8000-000000000005");
    private static readonly Guid OtherProject = Guid.Parse("15415415-0000-4000-8000-000000000006");
    private static readonly Guid Eml = Guid.Parse("15415415-0000-4000-8000-000000000011");
    private static readonly Guid Attachment = Guid.Parse("15415415-0000-4000-8000-000000000012");
    private static readonly Guid SavedAttachment = Guid.Parse("15415415-0000-4000-8000-000000000013");
    private static readonly Guid HandLinked = Guid.Parse("15415415-0000-4000-8000-000000000014");
    private static readonly Guid Organization = Guid.Parse("15415415-0000-4000-8000-000000000021");
    private static readonly Guid WorkAssignment = Guid.Parse("15415415-0000-4000-8000-000000000022");

    private const string Marker = EmailDocumentFilingMirror.PendingMarkerColumn;
    private const int ChatType = 100000001;

    private static EntityReference MatterRef(Guid id) => new("sprk_matter", id);

    private static EntityReference ProjectRef(Guid id) => new("sprk_project", id);

    /// <summary>
    /// The world: an email communication filed to <see cref="OldMatter"/>, the records it can move to, and the REAL resolver
    /// composed with the mirror (resolved from a scope of its own per re-file). The app-only reader answers from
    /// <see cref="Directory"/>; the reconciler and the restamper read worlds of their own (<see cref="Shares"/>, <see cref="Stamps"/>).
    /// </summary>
    private sealed class Rig
    {
        public OwnershipDirectory Directory { get; } = OwnershipDirectory.Standard();
        public SecureChildShareWorld Shares { get; } = SecureChildShareWorld.Standard();
        public SecureChildShareWorld Stamps { get; } = SecureChildShareWorld.Standard();
        public Mock<IRelocatedFileIndexing> Indexing { get; } = new(MockBehavior.Strict);

        /// <summary>What the index facade answers for a refresh (the default: settled).</summary>
        public Func<RefiledDocumentIndexRequest, RelocatedFileIndexOutcome> IndexOutcome { get; set; } = _ => RelocatedFileIndexOutcome.Done("enqueued");
        public CapturingLogger<EmailDocumentFilingMirror> MirrorLog { get; } = new();
        public Mock<IGenericEntityService> AppOnly { get; } = new(MockBehavior.Strict);
        public RecordOwnershipResolver Resolver { get; }

        /// <summary>Every listing of a communication's email documents the mirror sent.</summary>
        public List<QueryExpression> DocumentListings { get; } = new();

        /// <summary>Every document filing write (the core's conditional write), with whether it was applied.</summary>
        public List<(Guid Id, Dictionary<string, object> Fields, bool Applied)> DocumentWrites { get; } = new();

        /// <summary>Every document re-file the mirror's core asked, with the resolver's answer (null: it threw).</summary>
        public List<(RecordReparent Request, RecordOwnerResolution? Answer)> DocumentReparents { get; } = new();

        /// <summary>Every marker write on a communication, with whether the stored Access Permission was refreshed first.</summary>
        public List<(Guid Id, object Value, bool AccessRefreshedFirst)> MarkerWrites { get; } = new();

        /// <summary>Every index refresh the mirror enqueued.</summary>
        public List<RefiledDocumentIndexRequest> IndexRefreshes { get; } = new();

        /// <summary>Every rights question the caller was asked (entity set, id).</summary>
        public List<(string Set, Guid Id)> RightsAsked { get; } = new();

        /// <summary>Runs before a document filing write reaches the row (so a test lands another writer's change first).</summary>
        public Action<Guid>? BeforeDocumentWrite { get; set; }

        public Exception? MarkerFault { get; set; }
        public Exception? ListingFault { get; set; }

        /// <summary>Owner writes to these rows are accepted and not applied (the owner read back is another writer's).</summary>
        public HashSet<Guid> OwnerWritesIgnored { get; } = new();

        private readonly List<Guid> _documents = new();
        private readonly IServiceProvider _scopes;

        /// <summary>The mirror as the host composes it (scoped), for the create-time helper (<c>AtCreate</c>).</summary>
        public EmailDocumentFilingMirror NewMirror() => _scopes.CreateScope().ServiceProvider.GetRequiredService<EmailDocumentFilingMirror>();

        public Rig()
        {
            Directory
                .WithOrdinaryRoot("sprk_matter", OldMatter)
                .WithOrdinaryRoot("sprk_matter", NewMatter)
                .WithOrdinaryRoot("sprk_project", Project)
                .WithOrdinaryRoot("sprk_project", OtherProject)
                .WithRecord("sprk_matter", OtherUnitMatter, OwnershipDirectory.CustomerChildBu, isSecure: false,
                    owningTeam: OwnershipDirectory.CustomerChildTeam);
            EmailCommunication(("sprk_regardingmatter", MatterRef(OldMatter)));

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
                    Update(table, id, fields);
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
                .Returns((RefiledDocumentIndexRequest request, CancellationToken _) =>
                {
                    IndexRefreshes.Add(request);
                    return Task.FromResult(IndexOutcome(request));
                });

            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SecureRecord:BusinessUnitName"] = OwnershipDirectory.SecureBuName,
                ["SecureRecord:OwnerTeamName"] = OwnershipDirectory.SecureOwnerTeamName,
                ["TENANT_ID"] = "00000000-0000-4000-8000-0000000000aa",
            }).Build();
            var restamper = SecureChildShareWorld.RestamperOver(() => Stamps);
            var children = SecureChildShareWorld.ReconcilerOver(() => Shares, new FakeRecordShareTable(), null!);

            // As the host composes it: the mirror is scoped and resolved by the resolver from a scope of its own (R2-S8 N1).
            RecordOwnershipResolver? resolver = null;
            var services = new ServiceCollection();
            services.AddScoped(_ => new EmailDocumentFilingMirror(
                new RecordingResolver(resolver!, this), restamper, children, AppOnly.Object, MirrorLog, Indexing.Object));
            var provider = services.BuildServiceProvider();
            _scopes = provider;
            resolver = new RecordOwnershipResolver(
                AppOnly.Object, configuration, NullLogger<RecordOwnershipResolver>.Instance,
                scopes: provider.GetRequiredService<IServiceScopeFactory>());
            Resolver = resolver;
        }

        /// <summary>The email communication, owned like its ordinary matter, with <paramref name="columns"/>.</summary>
        public Rig EmailCommunication(params (string Column, object Value)[] columns)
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
            Directory.WithRecord("sprk_communication", Communication, OwnershipDirectory.ChildBu,
                owningTeam: OwnershipDirectory.ChildTeam, extra: extra);
            return this;
        }

        /// <summary>A document in every world, owned like the ordinary records, holding <paramref name="columns"/>.</summary>
        public Rig Document(Guid id, params (string Column, object Value)[] columns)
        {
            Directory.WithRecord("sprk_document", id, OwnershipDirectory.ChildBu, owningTeam: OwnershipDirectory.ChildTeam,
                extra: columns.ToDictionary(c => c.Column, c => c.Value));
            Shares.Add("sprk_document", id, ("owningteam", new EntityReference("team", SecureChildShareWorld.GeneralTeam)));
            Stamps.Add("sprk_document", id);
            _documents.Add(id);
            return this;
        }

        /// <summary>The .eml archive of the communication, holding <paramref name="filing"/>.</summary>
        public Rig EmlArchive(params (string Column, object Value)[] filing) =>
            Document(Eml, filing
                .Append(("sprk_relatedcommunication", (object)new EntityReference("sprk_communication", Communication)))
                .Append(("sprk_isemailarchive", (object)true))
                .ToArray());

        /// <summary>The standard set: the .eml (a direct matter, as the archive link wrote it before), an attachment linked to
        /// the communication, an attachment saved under the .eml only, and a document hand-linked to the same matter.</summary>
        public Rig StandardDocuments()
        {
            EmlArchive(("sprk_matter", MatterRef(OldMatter)));
            Document(Attachment,
                ("sprk_sourcetype", (object)new OptionSetValue(659490004)), ("sprk_relatedcommunication", new EntityReference("sprk_communication", Communication)),
                ("sprk_relatedmatter", MatterRef(OldMatter)));
            Document(SavedAttachment,
                ("sprk_parentdocument", new EntityReference("sprk_document", Eml)),
                ("sprk_relatedmatter", MatterRef(OldMatter)));
            Document(HandLinked, ("sprk_matter", MatterRef(OldMatter)));
            return this;
        }

        /// <summary>A caller holding <paramref name="rights"/> on every record (each question recorded), or one whose rights
        /// question throws <paramref name="fault"/>.</summary>
        public SecureRemovalCaller Caller(AccessRights rights, Exception? fault = null) => new(
            _ => Task.FromResult<Guid?>(OwnershipDirectory.CallerUserId),
            (_, _) => Task.FromResult(AccessRights.Read | AccessRights.Write | AccessRights.Append | AccessRights.AppendTo),
            (set, id, _) =>
            {
                // Task 154 (uac-r2 gate F1 rule D): a person's Write on a document that follows the communication.
                if (set == "sprk_documents")
                {
                    DocumentRightsAsked.Add(id);
                    return Task.FromResult(NotWritable.Contains(id) ? rights & ~AccessRights.Write : rights | AccessRights.Write);
                }

                RightsAsked.Add((set, id));
                return fault is null ? Task.FromResult(rights) : Task.FromException<AccessRights>(fault);
            });

        /// <summary>Every question about a caller's rights on an email document (Write, uac-r2 gate F1 rule D).</summary>
        public List<Guid> DocumentRightsAsked { get; } = new();

        /// <summary>The documents a <see cref="Caller"/> may not write (every other one it may).</summary>
        public HashSet<Guid> NotWritable { get; } = new();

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
                    return Task.CompletedTask;
                },
                CancellationToken.None);

        public Entity Row(Guid id) => Directory.Row("sprk_document", id);

        public Entity CommunicationRow => Directory.Row("sprk_communication", Communication);

        public IEnumerable<(Guid Id, Dictionary<string, object> Fields, bool Applied)> WritesTo(Guid id) =>
            DocumentWrites.Where(w => w.Id == id);

        private EntityCollection Answer(QueryExpression query)
        {
            if (query.EntityName == "sprk_document"
                && query.Criteria.Conditions.Any(c => c.AttributeName is "sprk_relatedcommunication" or "sprk_parentdocument"))
            {
                DocumentListings.Add(query);
                if (ListingFault is { } fault)
                    throw fault;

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

        private void Update(string table, Guid id, Dictionary<string, object> fields)
        {
            if (table == "sprk_communication" && fields.TryGetValue(Marker, out var value))
            {
                MarkerWrites.Add((id, value,
                    Stamps.AccessPermissionWrites.Any(w => w.Table == "sprk_communication" && w.Id == id)));
                if (MarkerFault is { } fault)
                    throw fault;
            }

            if (fields.ContainsKey("ownerid") && OwnerWritesIgnored.Contains(id))
                return;

            Directory.Update(table, id, fields);
        }

        private void UpdateIfVersion(string table, Guid id, string version, Dictionary<string, object> fields)
        {
            // Task 154 part 2 (rule F): the marker is set and cleared conditionally on the communication's row version.
            if (table == "sprk_communication" && fields.TryGetValue(Marker, out var marker))
            {
                if (MarkerFault is { } fault)
                    throw fault;

                Directory.UpdateIfVersion(table, id, version, fields);
                MarkerWrites.Add((id, marker,
                    Stamps.AccessPermissionWrites.Any(w => w.Table == "sprk_communication" && w.Id == id)));
                return;
            }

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

                return;
            }

            if (fields.ContainsKey("ownerid") && OwnerWritesIgnored.Contains(id))
            {
                if (Directory.Version(table, id).ToString(System.Globalization.CultureInfo.InvariantCulture) != version)
                    throw new System.Data.DBConcurrencyException("Test: the row moved.");
                return;
            }

            Directory.UpdateIfVersion(table, id, version, fields);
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

    /// <summary>Records each document re-file the mirror's core asks, with the answer, then hands it to the real resolver.</summary>
    private sealed class RecordingResolver(IRecordOwnershipResolver inner, Rig rig) : IRecordOwnershipResolver
    {
        public Task<Guid?> ResolveOwningTeamAsync(RecordOwnershipContext context, CancellationToken ct) =>
            inner.ResolveOwningTeamAsync(context, ct);

        public Task<RecordOwnerResolution> ResolveOwnerAsync(RecordOwnershipContext context, CancellationToken ct) =>
            inner.ResolveOwnerAsync(context, ct);

        public async Task<RecordOwnerResolution> ReparentAsync(
            RecordReparent request, Func<CancellationToken, Task> applyChange, CancellationToken ct)
        {
            try
            {
                var answer = await inner.ReparentAsync(request, applyChange, ct);
                rig.DocumentReparents.Add((request, answer));
                return answer;
            }
            catch
            {
                rig.DocumentReparents.Add((request, null));
                throw;
            }
        }
    }

    private static RecordReparent RefileOf(
        SecureRemovalCaller? caller, params (string Column, EntityReference? Target)[] changes) => new()
        {
            EntityLogicalName = "sprk_communication",
            RecordId = Communication,
            ParentChanges = changes.ToDictionary(c => c.Column, c => c.Target),
            WhenUnfiled = UnfiledOwnership.KeepCreator,
            SecureExitCaller = caller,
        };

    private static RecordReparent MoveTo(Guid matter, SecureRemovalCaller? caller = null) =>
        RefileOf(caller, ("sprk_regardingmatter", MatterRef(matter)));

    private static Guid? Held(Entity row, string column) => row.GetAttributeValue<EntityReference>(column)?.Id;

    /// <summary>Option A (owner 2026-12-05): <paramref name="matter"/>, the communication's primary, is in the document's DIRECT
    /// matter lookup, and the related twin holds nothing (a stale related value the mirror owns is cleared).</summary>
    private static void ShouldBeFiledOnlyTo(Entity row, Guid matter)
    {
        Held(row, "sprk_matter").Should().Be(matter, "the communication's primary goes to the direct lookup of its table");
        row.Attributes.ContainsKey("sprk_relatedmatter").Should().BeFalse("a stale related value the mirror owns is cleared");
    }

    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // What is mirrored
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ReFilingAnEmail_FilesEveryEmailDocumentToTheNewRecord_InItsDirectColumn_AndLeavesAHandLinkedDocumentAlone()
    {
        var rig = new Rig().StandardDocuments();
        var handLinkedVersion = rig.Directory.Version("sprk_document", HandLinked);

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        Held(rig.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter);
        ShouldBeFiledOnlyTo(rig.Row(Eml), NewMatter);
        ShouldBeFiledOnlyTo(rig.Row(Attachment), NewMatter);
        ShouldBeFiledOnlyTo(rig.Row(SavedAttachment), NewMatter);
        Held(rig.Row(Eml), "sprk_relatedcommunication").Should().Be(Communication, "the communication link is never touched");
        Held(rig.Row(SavedAttachment), "sprk_parentdocument").Should().Be(Eml, "the parent document link is never touched");

        Held(rig.Row(HandLinked), "sprk_matter").Should().Be(OldMatter, "a document hand-linked to the record is not the email's");
        rig.Directory.Version("sprk_document", HandLinked).Should().Be(handLinkedVersion);
        rig.WritesTo(HandLinked).Should().BeEmpty();

        rig.MarkerWrites.Should().BeEmpty();
        rig.RightsAsked.Should().Equal(("sprk_matters", NewMatter));
        rig.IndexRefreshes.Select(r => r.DocumentId).Should().BeEquivalentTo(
            new[] { Eml, Attachment, SavedAttachment }, "one index refresh per changed document");
        rig.IndexRefreshes.Should().OnlyContain(r => r.Source == EmailDocumentFilingMirror.IndexSourceTag);
    }

    [Fact]
    public async Task TheIndexRefreshesOfOnePass_ShareOneRefilePassKey_AndSettledRefreshesAreNotReportedPending()
    {
        var rig = new Rig().StandardDocuments();
        rig.Directory.Write("sprk_document", Eml, new() { ["sprk_graphdriveid"] = "drive-1", ["sprk_graphitemid"] = "item-eml" });

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)));

        answer.IndexRefreshPending.Should().BeFalse();
        rig.IndexRefreshes.Should().HaveCount(3);
        rig.IndexRefreshes.Select(r => r.VersionDiscriminator).Distinct().Should().ContainSingle()
            .Which.Should().StartWith("refile-");
        var eml = rig.IndexRefreshes.Single(r => r.DocumentId == Eml);
        eml.DriveId.Should().Be("drive-1", "the ids are the document row's own");
        eml.ItemId.Should().Be("item-eml");
        rig.MirrorLog.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task AnIndexRefreshThatIsNotSettled_IsLoggedAWarningNamingTheDocument_AndReportedPending_ButTheReFileIsDone()
    {
        var rig = new Rig().StandardDocuments();
        rig.IndexOutcome = r => r.DocumentId == Attachment
            ? RelocatedFileIndexOutcome.Pending("no tenant id is configured")
            : RelocatedFileIndexOutcome.Done("enqueued");

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse("the documents' filing is whole; only their index is behind");
        answer.IndexRefreshPending.Should().BeTrue();
        ShouldBeFiledOnlyTo(rig.Row(Attachment), NewMatter);
        rig.MarkerWrites.Should().BeEmpty();
        rig.IndexRefreshes.Should().HaveCount(3, "a pending refresh does not stop the others");
        rig.MirrorLog.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning)
            .Which.Message.Should().Contain(Attachment.ToString("D")).And.NotContain(Eml.ToString("D"));
    }

    [Fact]
    public async Task AnIndexFacadeThatThrows_IsALoggedWarning_ReportedPending_AndNeverFailsTheReFile()
    {
        var rig = new Rig().StandardDocuments();
        rig.IndexOutcome = _ => throw new InvalidOperationException("search is down");

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        answer.IndexRefreshPending.Should().BeTrue();
        rig.MirrorLog.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(Eml.ToString("D")));
    }

    [Fact]
    public async Task ReFilingAnEmailToSeveralRecords_FilesItsDocumentsToEveryOne()
    {
        var rig = new Rig().StandardDocuments();

        var answer = await rig.RefileAsync(RefileOf(
            rig.Caller(ReadAndAppendTo), ("sprk_regardingmatter", MatterRef(NewMatter)), ("sprk_regardingproject", ProjectRef(Project))));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        foreach (var document in new[] { Eml, Attachment, SavedAttachment })
        {
            ShouldBeFiledOnlyTo(rig.Row(document), NewMatter);
            Held(rig.Row(document), "sprk_relatedproject").Should().Be(Project, "a record that is not the primary goes to related");
            rig.Row(document).Attributes.ContainsKey("sprk_project").Should().BeFalse("only the primary takes a direct column");
        }

        rig.RightsAsked.Should().BeEquivalentTo(new[] { ("sprk_matters", NewMatter), ("sprk_projects", Project) });
    }

    [Fact]
    public async Task ThePrimaryIsTheRecordTheCommunicationsPairNames_NotTheFirstInPriorityOrder()
    {
        // The pair (sprk_regardingrecordid) names the project, so the project is the primary although the matter comes first in
        // RegardingFieldMap order: the project takes its direct column, the matter its related one.
        var rig = new Rig().StandardDocuments();
        rig.EmailCommunication(("sprk_regardingmatter", MatterRef(OldMatter)), ("sprk_regardingrecordid", Project.ToString()));

        var answer = await rig.RefileAsync(RefileOf(
            rig.Caller(ReadAndAppendTo), ("sprk_regardingmatter", MatterRef(NewMatter)), ("sprk_regardingproject", ProjectRef(Project))));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        foreach (var document in new[] { Eml, Attachment, SavedAttachment })
        {
            Held(rig.Row(document), "sprk_project").Should().Be(Project);
            Held(rig.Row(document), "sprk_relatedmatter").Should().Be(NewMatter);
            rig.Row(document).Attributes.ContainsKey("sprk_matter").Should().BeFalse("the old direct value is cleared");
            rig.Row(document).Attributes.ContainsKey("sprk_relatedproject").Should().BeFalse();
        }
    }

    private static readonly Guid ServiceRequest = Guid.Parse("15415415-0000-4000-8000-000000000031");

    [Fact]
    public async Task BudgetInquiryShape_AReFile_LeavesTheMatterInItsDirectColumn_AndTheServiceRequestInItsRelatedColumn()
    {
        // The pair names the service request (the primary), which has no direct column, and the email is also filed to a matter.
        // The governing record is then the matter — the first record in RegardingFieldMap order whose table has a direct column,
        // as D-218's archive link chose it — so a re-file of the matter leaves it in sprk_matter, never in sprk_relatedmatter.
        var serviceRequest = new EntityReference("sprk_servicerequest", ServiceRequest);
        var rig = new Rig();
        rig.Directory.WithRecord("sprk_servicerequest", ServiceRequest, OwnershipDirectory.ChildBu,
            owningTeam: OwnershipDirectory.ChildTeam);
        rig.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)), ("sprk_regardingservicerequest", serviceRequest),
            ("sprk_regardingrecordid", ServiceRequest.ToString()));
        rig.StandardDocuments();

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        foreach (var document in new[] { Eml, Attachment, SavedAttachment })
        {
            ShouldBeFiledOnlyTo(rig.Row(document), NewMatter);
            Held(rig.Row(document), "sprk_relatedservicerequest").Should().Be(
                ServiceRequest, "the primary has no direct column, so it goes to its related column");
        }

        rig.MarkerWrites.Should().BeEmpty();
    }

    private static readonly Guid Event = Guid.Parse("15415415-0000-4000-8000-000000000032");
    private static readonly Guid Person = Guid.Parse("15415415-0000-4000-8000-000000000033");

    /// <summary>Review F4: D-218 walks the filing primary first and stops at the first record DocumentAssociationMap maps. An
    /// event maps to sprk_relatedevent and a contact to sprk_relatedcontact, so an event- or contact-primary communication puts
    /// that record in its related column and NOTHING direct; the matter goes to its related column.</summary>
    public static TheoryData<string, string, Guid, string> RelatedOnlyPrimaries => new()
    {
        { "sprk_regardingevent", "sprk_event", Event, "sprk_relatedevent" },
        { "sprk_regardingperson", "contact", Person, "sprk_relatedcontact" },
    };

    [Theory]
    [MemberData(nameof(RelatedOnlyPrimaries))]
    public async Task AnEventOrContactPrimary_AReFileOfTheMatter_FilesThePrimaryAndTheMatterInTheirRelatedColumns_AndNothingDirect(
        string regardingColumn, string table, Guid primary, string relatedColumn)
    {
        var rig = new Rig();
        rig.Directory.WithRecord(table, primary, OwnershipDirectory.ChildBu, owningTeam: OwnershipDirectory.ChildTeam);
        rig.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)), (regardingColumn, new EntityReference(table, primary)),
            ("sprk_regardingrecordid", primary.ToString()));
        rig.StandardDocuments();

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        foreach (var document in new[] { Eml, Attachment, SavedAttachment })
        {
            Held(rig.Row(document), relatedColumn).Should().Be(primary, "the primary is the record D-218 links, in the column it maps");
            Held(rig.Row(document), "sprk_relatedmatter").Should().Be(NewMatter, "the matter is not governing, so it is related");
            foreach (var direct in EmailDocumentFilingMap.DirectFields)
                rig.Row(document).Attributes.ContainsKey(direct.LogicalName).Should().BeFalse($"nothing goes direct ({direct.LogicalName})");
        }

        rig.MarkerWrites.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(RelatedOnlyPrimaries))]
    public async Task ArchiveCreate_AnEventOrContactPrimary_LinksThePrimaryAndTheMatterInTheirRelatedColumns_AndNothingDirect(
        string regardingColumn, string table, Guid primary, string relatedColumn)
    {
        // Review F4: the archive create reads THE same mapping. D-218 linked the event or contact only, in its related column;
        // the matter is added in its related column, never in sprk_matter. Refreshed at once, as D-218 refreshed it.
        // Task 158 round 5a: driven through the create-time helper itself (EmailDocumentFilingMirror.CreateFiling.PlanAsync), not
        // a re-implementation of its staging.
        var rig = new Rig();
        rig.Directory.WithRecord(table, primary, OwnershipDirectory.ChildBu, owningTeam: OwnershipDirectory.ChildTeam);
        var standard = ("sprk_accesspermission", (object)new OptionSetValue(InheritedAccessPermission.Standard));
        rig.Stamps.Add(table, primary, standard).Add("sprk_matter", NewMatter, standard).Add("sprk_communication", Communication, standard);
        var communication = new Entity("sprk_communication", Communication)
        {
            ["sprk_communicationtype"] = new OptionSetValue(100000000),
            ["sprk_regardingmatter"] = MatterRef(NewMatter),
            [regardingColumn] = new EntityReference(table, primary),
            ["sprk_regardingrecordid"] = primary.ToString(),
            ["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Resolved), // task 158 ruling 1: only Resolved links
        };
        var document = new Entity("sprk_document", Guid.NewGuid())
        {
            ["sprk_relatedcommunication"] = new EntityReference("sprk_communication", Communication),
            ["sprk_sourcetype"] = new OptionSetValue(EmailDocumentClassifier.SourceTypeEmailAttachment),
        };

        var plan = await rig.NewMirror().AtCreate.PlanAsync(document, Communication, communication, null, CancellationToken.None);

        plan.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.Filed, plan.ReasonCode);
        plan.Columns.Should().ContainKey(relatedColumn).WhoseValue.Should().BeEquivalentTo(new EntityReference(table, primary));
        plan.Columns["sprk_relatedmatter"].Should().BeEquivalentTo(MatterRef(NewMatter));
        foreach (var direct in EmailDocumentFilingMap.DirectFields)
            plan.Columns.ContainsKey(direct.LogicalName).Should().BeFalse($"nothing goes direct ({direct.LogicalName})");
    }

    private static readonly Guid LateEml = Guid.Parse("15415415-0000-4000-8000-0000000000f2");
    private static readonly Guid EarlyChild = Guid.Parse("15415415-0000-4000-8000-0000000000f1");

    [Fact]
    public async Task APass_ReFilesAnArchiveBeforeTheDocumentsSavedUnderIt_WhateverTheirIds()
    {
        // Review K6: the child's id sorts before its archive's; the archive is still written first.
        var rig = new Rig();
        rig.Document(LateEml,
            ("sprk_matter", MatterRef(OldMatter)),
            ("sprk_relatedcommunication", new EntityReference("sprk_communication", Communication)),
            ("sprk_isemailarchive", true));
        rig.Document(EarlyChild,
            ("sprk_parentdocument", new EntityReference("sprk_document", LateEml)),
            ("sprk_relatedmatter", MatterRef(OldMatter)));

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)));

        answer.DocumentFilingUnfinished.Should().BeFalse();
        rig.DocumentWrites.Where(w => w.Applied).Select(w => w.Id).Should().Equal(LateEml, EarlyChild);
        ShouldBeFiledOnlyTo(rig.Row(LateEml), NewMatter);
        ShouldBeFiledOnlyTo(rig.Row(EarlyChild), NewMatter);
    }

    [Fact]
    public async Task AWriteThatCommitsAndThenThrows_StillAlignsTheDocuments_AndTheFailureIsRethrown()
    {
        // Review F2: the change lands, then the write call throws (a lost response). The documents follow the communication as
        // re-read, or it is marked; the writer still sees the failure.
        var rig = new Rig().StandardDocuments();
        var request = MoveTo(NewMatter, rig.Caller(ReadAndAppendTo));
        var lost = new HttpRequestException("the response was lost after the change committed");

        var act = () => rig.Resolver.ReparentAsync(
            request,
            _ =>
            {
                rig.Directory.Write("sprk_communication", Communication,
                    request.ParentChanges.ToDictionary(c => c.Key, c => (object?)c.Value));
                throw lost;
            },
            CancellationToken.None);

        (await act.Should().ThrowAsync<HttpRequestException>()).Which.Should().BeSameAs(lost);
        Held(rig.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter, "the change committed");
        foreach (var document in new[] { Eml, Attachment, SavedAttachment })
            ShouldBeFiledOnlyTo(rig.Row(document), NewMatter);
        rig.MarkerWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task AHostWithAScopeFactoryButNoMirror_FailsTheCommunicationsReFile_BeforeAnythingIsWritten()
    {
        // Review adr warning: production composition resolves the mirror with GetRequiredService. A host that composes the
        // resolver with a scope factory and forgets the mirror is a defect; it must not re-file a communication without its
        // email documents.
        var rig = new Rig().StandardDocuments();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SecureRecord:BusinessUnitName"] = OwnershipDirectory.SecureBuName,
            ["SecureRecord:OwnerTeamName"] = OwnershipDirectory.SecureOwnerTeamName,
        }).Build();
        var withoutMirror = new RecordOwnershipResolver(
            rig.AppOnly.Object, configuration, NullLogger<RecordOwnershipResolver>.Instance,
            scopes: new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>());
        var written = false;

        var act = () => withoutMirror.ReparentAsync(
            MoveTo(NewMatter),
            _ =>
            {
                written = true;
                return Task.CompletedTask;
            },
            CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        written.Should().BeFalse();
        Held(rig.CommunicationRow, "sprk_regardingmatter").Should().Be(OldMatter);
    }

    [Fact]
    public async Task AWriteThatThrowsBeforeItLands_LeavesEveryDocumentWhereItIs()
    {
        // Must not fire: the same alignment runs, re-reads C, finds its filing unchanged (the .eml already holds it) and writes
        // nothing.
        var rig = new Rig().EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        var refused = new HttpRequestException("the write was refused");

        var act = () => rig.Resolver.ReparentAsync(
            MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)), _ => throw refused, CancellationToken.None);

        (await act.Should().ThrowAsync<HttpRequestException>()).Which.Should().BeSameAs(refused);
        Held(rig.CommunicationRow, "sprk_regardingmatter").Should().Be(OldMatter);
        Held(rig.Row(Eml), "sprk_matter").Should().Be(OldMatter);
        rig.DocumentWrites.Should().BeEmpty();
        rig.MarkerWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task AReFile_WritesTheNewDirect_TheOthersToRelated_AndClearsTheStaleValues_InOneUpdate()
    {
        // Uac-r2 condition 2: the new direct value, the other records moved to related and every stale value cleared go in ONE
        // conditional update per document.
        var rig = new Rig();
        rig.EmailCommunication(("sprk_regardingmatter", MatterRef(OldMatter)), ("sprk_regardingproject", ProjectRef(Project)));
        rig.EmlArchive(("sprk_project", ProjectRef(Project)), ("sprk_relatedmatter", MatterRef(OldMatter)));

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)));

        answer.DocumentFilingUnfinished.Should().BeFalse();
        var write = rig.WritesTo(Eml).Should().ContainSingle("one update carries the whole change").Subject;
        write.Applied.Should().BeTrue();
        write.Fields.Keys.Should().BeEquivalentTo("sprk_matter", "sprk_relatedproject", "sprk_project", "sprk_relatedmatter");
        ((EntityReference)write.Fields["sprk_matter"]).Id.Should().Be(NewMatter);
        ((EntityReference)write.Fields["sprk_relatedproject"]).Id.Should().Be(Project);
        write.Fields["sprk_project"].Should().Be(DBNull.Value);
        write.Fields["sprk_relatedmatter"].Should().Be(DBNull.Value);
        ShouldBeFiledOnlyTo(rig.Row(Eml), NewMatter);
        Held(rig.Row(Eml), "sprk_relatedproject").Should().Be(Project);
        rig.Row(Eml).Attributes.ContainsKey("sprk_project").Should().BeFalse();
    }

    [Fact]
    public async Task WhenThatOneUpdateFails_TheDocumentKeepsItsOldDirectAndRelatedValues_AndTheReFileIsUnfinished()
    {
        // Uac-r2 condition 2, the negative: the update fails every pass, so nothing of it lands — no new direct value alone, no
        // related value moved alone, no stale value cleared alone.
        var rig = new Rig();
        rig.EmailCommunication(("sprk_regardingmatter", MatterRef(OldMatter)), ("sprk_regardingproject", ProjectRef(Project)));
        rig.EmlArchive(("sprk_project", ProjectRef(Project)), ("sprk_relatedmatter", MatterRef(OldMatter)));
        rig.BeforeDocumentWrite = id =>
        {
            if (id == Eml)
                throw new InvalidOperationException("Test: Dataverse refused the update.");
        };

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse("the communication's change stands");
        answer.DocumentFilingUnfinished.Should().BeTrue();
        rig.MarkerWrites.Should().ContainSingle();
        Held(rig.Row(Eml), "sprk_project").Should().Be(Project, "the old direct value is kept");
        Held(rig.Row(Eml), "sprk_relatedmatter").Should().Be(OldMatter, "the old related value is kept");
        rig.Row(Eml).Attributes.ContainsKey("sprk_matter").Should().BeFalse("no new direct value lands alone");
        rig.Row(Eml).Attributes.ContainsKey("sprk_relatedproject").Should().BeFalse("no record moves to related alone");
        rig.AppOnly.Invocations
            .Where(i => i.Method.Name == nameof(IGenericEntityService.UpdateAsync)
                        && (string)i.Arguments[0] == "sprk_document" && (Guid)i.Arguments[1] == Eml)
            .Should().BeEmpty("the document is only ever written by the one conditional update");
        rig.AppOnly.Invocations
            .Where(i => i.Method.Name == nameof(IGenericEntityService.UpdateIfRowVersionMatchesAsync)
                        && (string)i.Arguments[0] == "sprk_document" && (Guid)i.Arguments[1] == Eml)
            .Should().HaveCount(EmailDocumentFilingMirror.MaxAlignAttempts)
            .And.OnlyContain(i => ((Dictionary<string, object>)i.Arguments[3]).Count == 4, "each attempt carries the whole change");
    }

    [Fact]
    public async Task UnfilingAnEmail_ClearsItsDocumentsFiling()
    {
        var rig = new Rig().StandardDocuments();

        var answer = await rig.RefileAsync(RefileOf(null, ("sprk_regardingmatter", null)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        foreach (var document in new[] { Eml, Attachment, SavedAttachment })
        {
            rig.Row(document).Attributes.ContainsKey("sprk_relatedmatter").Should().BeFalse();
            rig.Row(document).Attributes.ContainsKey("sprk_matter").Should().BeFalse();
        }

        // Uac-r2 gate F-2 (record-set ruling): each document is filed to exactly the communication's records before the write
        // (the old matter; the attachments in its related column), so a re-file with no person may move them all.
        answer.EmailDocumentsNotMovedWithoutPerson.Should().BeEmpty();

        // Filed under nothing, with no person to own them: the documents keep the owner they have (#2468's unfiled answer).
        rig.Directory.Assignments.Should().NotContain(a => a.Id == Eml || a.Id == Attachment || a.Id == SavedAttachment);
        Held(rig.Row(HandLinked), "sprk_matter").Should().Be(OldMatter);
    }

    [Fact]
    public async Task AChangeThatSetsOnlyANonParentRegardingLookup_RunsTheMirror_AndAlignsItsDocuments()
    {
        // Owner 2026-12-06, option A (task 158 part 3; supersedes the 2026-12-05 option B this case first pinned): a change that
        // reaches the resolver and sets only a regarding lookup that is no ownership parent (an organization) runs the same
        // session as a parent move — the person's rights are asked before the write and the documents that follow C are aligned.
        var rig = new Rig().StandardDocuments();

        var answer = await rig.RefileAsync(new RecordReparent
        {
            EntityLogicalName = "sprk_communication",
            RecordId = Communication,
            ParentChanges = new Dictionary<string, EntityReference?>(),
            RegardingLinksSet = new Dictionary<string, EntityReference>
            {
                ["sprk_regardingorganization"] = new("sprk_organization", Organization),
            },
            WhenUnfiled = UnfiledOwnership.KeepCreator,
            SecureExitCaller = rig.Caller(ReadAndAppendTo),
        });

        answer.IsRefused.Should().BeFalse(answer.Reason);
        Held(rig.CommunicationRow, "sprk_regardingorganization").Should().Be(Organization, "the change itself was written");
        answer.DocumentFilingUnfinished.Should().BeFalse();
        rig.DocumentListings.Should().NotBeEmpty("the mirror ran: its documents were listed");
        rig.RightsAsked.Should().NotBeEmpty("the person's rights were asked before the write");
        Held(rig.Row(Eml), "sprk_matter").Should().Be(OldMatter);
        Held(rig.Row(Eml), "sprk_relatedorganization").Should().Be(Organization, "the .eml follows C");
    }

    [Fact]
    public async Task AfterANonParentOnlyChange_TheNextParentMove_MirrorsEveryOneOfTheCommunicationsRecords()
    {
        // Option B, second half (owner 2026-12-05, Q2): when the mirror runs it files ALL of C's records, so the organization
        // the earlier change linked reaches the documents with the next parent move.
        var rig = new Rig().StandardDocuments();
        await rig.RefileAsync(new RecordReparent
        {
            EntityLogicalName = "sprk_communication",
            RecordId = Communication,
            ParentChanges = new Dictionary<string, EntityReference?>(),
            RegardingLinksSet = new Dictionary<string, EntityReference>
            {
                ["sprk_regardingorganization"] = new("sprk_organization", Organization),
            },
            WhenUnfiled = UnfiledOwnership.KeepCreator,
        });

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        foreach (var document in new[] { Eml, Attachment, SavedAttachment })
        {
            ShouldBeFiledOnlyTo(rig.Row(document), NewMatter);
            Held(rig.Row(document), "sprk_relatedorganization").Should().Be(Organization);
        }

        rig.RightsAsked.Select(r => r.Id).Should().BeEquivalentTo(new[] { NewMatter, Organization });
        Held(rig.Row(HandLinked), "sprk_relatedorganization").Should().BeNull();
    }

    [Fact]
    public async Task AReFileThatLandsWhileTheDocumentsMove_IsReadAgain_AndTheDocumentsEndOnTheCommunicationsFinalFiling()
    {
        // Concurrency (M1, R2-S6): a second re-file of C (to Z) lands after this one's change and before its documents are all
        // written. The documents end on C's FINAL filing, re-read, not on what this re-file wrote.
        var rig = new Rig().StandardDocuments();
        var landed = false;
        rig.BeforeDocumentWrite = _ =>
        {
            if (landed)
                return;
            landed = true;
            rig.Directory.Write("sprk_communication", Communication,
                new Dictionary<string, object?> { ["sprk_regardingmatter"] = MatterRef(OtherUnitMatter) });
        };

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        Held(rig.CommunicationRow, "sprk_regardingmatter").Should().Be(OtherUnitMatter);
        foreach (var document in new[] { Eml, Attachment, SavedAttachment })
            ShouldBeFiledOnlyTo(rig.Row(document), OtherUnitMatter);
        rig.MarkerWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task TheMirrorNeverReEnters_ADocumentsReFileListsNothing_AndEveryListingIsKeyedOnTheCommunication()
    {
        // Idempotent (review N2): a document's own re-file runs through the same resolver, but runs no mirror of its own.
        var rig = new Rig().StandardDocuments();

        await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)));

        rig.DocumentReparents.Should().NotBeEmpty().And.OnlyContain(r => r.Request.EntityLogicalName == "sprk_document");
        rig.DocumentListings.Should().NotBeEmpty().And.OnlyContain(q => q.Criteria.Conditions.All(
            c => c.Values.OfType<Guid>().All(id => id == Communication || id == Eml)));
        rig.WritesTo(Eml).Should().ContainSingle("an aligned document is not written again");
        rig.WritesTo(Attachment).Should().ContainSingle();
        rig.WritesTo(SavedAttachment).Should().ContainSingle();
    }

    [Fact]
    public async Task ReFilingASuggestedEmail_WritesNothingToItsDocuments()
    {
        var rig = new Rig().StandardDocuments();
        rig.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)));

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse("an unconfirmed filing is not mirrored, so nothing is unfinished");
        rig.DocumentWrites.Should().BeEmpty();
        rig.MarkerWrites.Should().BeEmpty();
        Held(rig.Row(Eml), "sprk_matter").Should().Be(OldMatter);
    }

    [Fact]
    public async Task ReFilingAnInvoiceSubmissionEmail_LeavesItsDocumentsAlone()
    {
        var rig = new Rig();
        rig.EmlArchive(("sprk_matter", MatterRef(OldMatter)), (InheritedAccessPermission.SubmissionMarkerColumn, true));

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        rig.DocumentWrites.Should().BeEmpty();
        rig.RightsAsked.Should().BeEmpty("nothing would be filed, so nothing is checked");
        Held(rig.Row(Eml), "sprk_matter").Should().Be(OldMatter);
    }

    [Fact]
    public async Task ReFilingAChatMessage_LeavesItsDocumentsAlone()
    {
        var rig = new Rig().StandardDocuments();
        rig.EmailCommunication(("sprk_regardingmatter", MatterRef(OldMatter)), ("sprk_communicationtype", new OptionSetValue(ChatType)));

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        rig.DocumentListings.Should().BeEmpty("only an email's documents are mirrored");
        rig.DocumentWrites.Should().BeEmpty();
        Held(rig.Row(Eml), "sprk_matter").Should().Be(OldMatter);
    }

    [Fact]
    public async Task ReFilingAnEmailWhoseDocumentsAlreadyHoldItsFiling_WritesNothing_IndexesNothing_AndAsksNothing()
    {
        var rig = new Rig();
        rig.EmlArchive(("sprk_matter", MatterRef(NewMatter)));
        var version = rig.Directory.Version("sprk_document", Eml);

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        rig.DocumentWrites.Should().BeEmpty();
        rig.IndexRefreshes.Should().BeEmpty();
        rig.RightsAsked.Should().BeEmpty("no document would change");
        rig.Directory.Version("sprk_document", Eml).Should().Be(version);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Review M5: the caller's Read and AppendTo on every target, before the communication's change is written
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData(AccessRights.Read)]
    [InlineData(AccessRights.AppendTo)]
    [InlineData(AccessRights.None)]
    public async Task ACallerWithoutReadAndAppendToOnTheNewRecord_IsRefused_AndNothingIsWritten_TheCommunicationIncluded(
        AccessRights rights)
    {
        var rig = new Rig().StandardDocuments();
        var communicationVersion = rig.Directory.Version("sprk_communication", Communication);

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(rights)));

        answer.IsRefused.Should().BeTrue();
        answer.MirrorTargetUnavailable.Should().BeTrue();
        answer.Reason.Should().NotContain(NewMatter.ToString("D"), "the refusal names nothing");
        Held(rig.CommunicationRow, "sprk_regardingmatter").Should().Be(OldMatter);
        rig.Directory.Version("sprk_communication", Communication).Should().Be(communicationVersion, "the communication was not written");
        rig.DocumentWrites.Should().BeEmpty();
        rig.IndexRefreshes.Should().BeEmpty();
    }

    [Fact]
    public async Task WhenTheCallersRightsCannotBeRead_TheReFileIsRefused_AndNothingIsWritten()
    {
        var rig = new Rig().StandardDocuments();

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo, new HttpRequestException("unreachable"))));

        answer.IsRefused.Should().BeTrue();
        answer.MirrorTargetUnavailable.Should().BeFalse("could not be checked is not the same answer as a no");
        answer.Reason.Should().Be(EmailDocumentFilingMirror.TargetUncheckedReason);
        Held(rig.CommunicationRow, "sprk_regardingmatter").Should().Be(OldMatter);
        rig.DocumentWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task WhenTheDocumentsCannotBeListedBeforeTheWrite_TheReFileIsRefused_AndNothingIsWritten()
    {
        var rig = new Rig().StandardDocuments();
        rig.ListingFault = new TimeoutException("Dataverse timed out.");

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeTrue();
        answer.Reason.Should().Be(EmailDocumentFilingMirror.TargetUncheckedReason);
        Held(rig.CommunicationRow, "sprk_regardingmatter").Should().Be(OldMatter);
        rig.DocumentWrites.Should().BeEmpty();
        rig.RightsAsked.Should().BeEmpty();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Review M3: a change that does not settle, the bounded re-align and the retry marker
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task WhenTheCommunicationsOwnerDoesNotSettle_AndItsFilingIsPutBack_NoDocumentIsWritten_AndTheFailureIsRethrown()
    {
        // A move into another business unit's matter; the owner write is accepted but another owner is read back, so the
        // resolver throws "unsettled" after the change was written, and puts the filing back. Uac-r2 gate K1 (rule G): C's filing
        // as re-read is the one read before the write, so nothing is aligned — the documents keep the shape they had (the
        // attachments' old matter in its related column), no write, no marker.
        var rig = new Rig().StandardDocuments();
        rig.OwnerWritesIgnored.Add(Communication);

        var act = () => rig.RefileAsync(MoveTo(OtherUnitMatter));

        await act.Should().ThrowAsync<RecordOwnerUnsettledException>();
        Held(rig.CommunicationRow, "sprk_regardingmatter").Should().Be(OldMatter, "the change was put back");
        rig.DocumentWrites.Should().BeEmpty();
        Held(rig.Row(Attachment), "sprk_relatedmatter").Should().Be(OldMatter);
        rig.MarkerWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task WhenTheCommunicationsChangeIsPutBack_NoDocumentIsWritten_AndNoMarkerIsSet()
    {
        // Review R1-1 under uac-r2 gate K1 (rule G): a fault after the change is written puts the filing back; C's filing as
        // re-read is then the one read before the write, so no document is aligned and nothing is marked. The original fault
        // still reaches the caller.
        var rig = new Rig().StandardDocuments();
        var failure = new InvalidOperationException("missing prvAssignsprk_communication");
        rig.Directory.AssignmentFault = failure;

        var act = () => rig.RefileAsync(MoveTo(OtherUnitMatter));

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        Held(rig.CommunicationRow, "sprk_regardingmatter").Should().Be(OldMatter, "the change was put back");
        rig.DocumentWrites.Should().BeEmpty();
        Held(rig.Row(Eml), "sprk_matter").Should().Be(OldMatter);
        Held(rig.Row(Attachment), "sprk_relatedmatter").Should().Be(OldMatter, "not re-shaped: C's filing did not change");
        Held(rig.Row(HandLinked), "sprk_matter").Should().Be(OldMatter, "a document hand-linked to the record is not the email's");
        rig.MarkerWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task AConcurrentChangeToADocument_IsReadAgain_AndTheNextPassFilesIt()
    {
        var rig = new Rig().StandardDocuments();
        var landed = false;
        rig.BeforeDocumentWrite = id =>
        {
            if (id != Eml || landed)
                return;
            landed = true;
            rig.Directory.Write("sprk_document", Eml, new() { ["sprk_documentdescription"] = "edited meanwhile" });
        };

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)));

        answer.DocumentFilingUnfinished.Should().BeFalse();
        rig.WritesTo(Eml).Select(w => w.Applied).Should().Equal(false, true);
        ShouldBeFiledOnlyTo(rig.Row(Eml), NewMatter);
        rig.Row(Eml).GetAttributeValue<string>("sprk_documentdescription").Should().Be("edited meanwhile", "never overwritten");
        rig.MarkerWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task ADocumentThatKeepsChanging_IsTriedAtMostTheCap_ThenTheReFileIsUnfinished_TheCommunicationIsMarked_AndItsChangeStands()
    {
        var rig = new Rig().StandardDocuments();
        rig.Stamps
            .Add("sprk_matter", NewMatter, ("sprk_accesspermission", new OptionSetValue(InheritedAccessPermission.Restricted)))
            .Add("sprk_communication", Communication,
                ("sprk_regardingmatter", MatterRef(NewMatter)),
                ("sprk_accesspermission", new OptionSetValue(InheritedAccessPermission.Standard)));
        rig.BeforeDocumentWrite = id =>
        {
            if (id == Eml)
                rig.Directory.Write("sprk_document", Eml, new() { ["sprk_documentdescription"] = Guid.NewGuid().ToString() });
        };

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse();
        answer.DocumentFilingUnfinished.Should().BeTrue();
        Held(rig.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter, "the communication's change stands");
        rig.WritesTo(Eml).Should().HaveCount(EmailDocumentFilingMirror.MaxAlignAttempts).And.OnlyContain(w => !w.Applied);
        ShouldBeFiledOnlyTo(rig.Row(Attachment), NewMatter);

        // The marker: one JSON value on the communication (when it was set, C's filing, the document that did not move), after
        // its stored Access Permission was refreshed (marker condition 3).
        var marker = rig.MarkerWrites.Should().ContainSingle().Subject;
        marker.Id.Should().Be(Communication);
        var written = EmailDocumentFilingPendingMarker.Parse(marker.Value.Should().BeOfType<string>().Subject);
        written.State.Should().Be(EmailDocumentFilingPendingMarker.MarkerState.Valid);
        written.Overflow.Should().BeFalse();
        written.Since.Kind.Should().Be(DateTimeKind.Utc);
        // Uac-r2 gate F1 rule A: prior is C's filing as read BEFORE the write (the old matter), never its filing after it — with
        // gate K-a's addition: the records this pass itself wrote documents to (the attachments, to the new matter).
        written.Prior.Select(r => (r.LogicalName, r.Id)).Should().BeEquivalentTo(new[] { ("sprk_matter", OldMatter), ("sprk_matter", NewMatter) });
        written.Pending.Should().Equal(Eml);
        marker.AccessRefreshedFirst.Should().BeTrue("the communication's inherited value is refreshed before it is marked");
        rig.CommunicationRow.GetAttributeValue<string>(Marker).Should().Be((string)marker.Value);

        // Marker condition 4: one Warning, naming the communication by its id only.
        var warning = rig.MirrorLog.Entries.Should().ContainSingle(e =>
            e.Level == LogLevel.Warning && e.Message.Contains("marked for the alignment pass")).Subject;
        warning.Message.Should().Contain(Communication.ToString())
            .And.NotContain(NewMatter.ToString()).And.NotContain(Eml.ToString());
    }

    [Fact]
    public async Task WhenThePendingDocumentsCannotBeListed_TheFirstMarkerIsTheCappedOverflowMarker_NeverNull()
    {
        // No caller: the check before the write lists nothing; the alignment's listing then faults, so the pending set is unknown.
        var rig = new Rig().StandardDocuments();
        rig.ListingFault = new TimeoutException("Dataverse timed out.");

        var answer = await rig.RefileAsync(MoveTo(NewMatter));

        answer.DocumentFilingUnfinished.Should().BeTrue();
        var marker = rig.MarkerWrites.Should().ContainSingle().Subject;
        var written = EmailDocumentFilingPendingMarker.Parse(marker.Value.Should().BeOfType<string>().Subject);
        written.State.Should().Be(EmailDocumentFilingPendingMarker.MarkerState.Valid);
        written.Overflow.Should().BeTrue();
        written.Pending.Should().BeEmpty();
        rig.MirrorLog.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Message.Contains("written as overflow"));
    }

    [Fact]
    public async Task WhenThePendingDocumentsCannotBeListed_OverAnExistingMarker_TheOverflowMarkerIsWritten()
    {
        // Uac-r2 gate K-b: the old, shorter list is never kept in place of a set that cannot be listed.
        const string existing = "{\"since\":\"2026-12-05T10:00:00.0000000Z\",\"prior\":[],\"pending\":[\"15415415-0000-4000-8000-000000000011\"]}";
        var rig = new Rig().StandardDocuments();
        rig.EmailCommunication(("sprk_regardingmatter", MatterRef(OldMatter)), (Marker, existing));
        rig.ListingFault = new TimeoutException("Dataverse timed out.");

        var answer = await rig.RefileAsync(MoveTo(NewMatter));

        answer.DocumentFilingUnfinished.Should().BeTrue();
        var marker = rig.MarkerWrites.Should().ContainSingle().Subject;
        var written = EmailDocumentFilingPendingMarker.Parse(marker.Value.Should().BeOfType<string>().Subject);
        written.State.Should().Be(EmailDocumentFilingPendingMarker.MarkerState.Valid);
        written.Overflow.Should().BeTrue();
        written.Prior.Select(r => r.Id).Should().Contain(OldMatter);
        rig.CommunicationRow.GetAttributeValue<string>(Marker).Should().Be((string)marker.Value);
        rig.MirrorLog.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Message.Contains("written as overflow"));
    }
    [Fact]
    public async Task WhenTheMarkerCannotBeWritten_ItIsLoggedCritical_AndTheReFileIsStillUnfinished()
    {
        var rig = new Rig().StandardDocuments();
        rig.MarkerFault = new InvalidOperationException("'sprk_communication' entity doesn't contain attribute.");
        rig.BeforeDocumentWrite = id =>
        {
            if (id == Eml)
                rig.Directory.Write("sprk_document", Eml, new() { ["sprk_documentdescription"] = Guid.NewGuid().ToString() });
        };

        var answer = await rig.RefileAsync(MoveTo(NewMatter, rig.Caller(ReadAndAppendTo)));

        answer.DocumentFilingUnfinished.Should().BeTrue();
        rig.MirrorLog.Entries.Should().ContainSingle(e => e.Level == LogLevel.Critical)
            .Which.Message.Should().Contain(Communication.ToString());
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Review R2-S5: a change that only moves records between columns
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ThePrimaryMovedFromItsRelatedColumnIntoItsDirectTwin_OnTheSameRecord_IsWrittenAsMovingNoParent()
    {
        // The converse of a secondary's move (option A): the .eml holds the communication's primary in its related column only,
        // so the mirror moves it into the direct twin. The same records, the same primary order: no parent moves. (Uac-r2 gate
        // F1: the .eml follows C — the matter is one C was filed to before; C's change clears its work assignment.)
        var rig = new Rig();
        rig.Directory.WithOrdinaryRoot("sprk_workassignment", WorkAssignment);
        rig.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(NewMatter)), ("sprk_regardingworkassignment", new EntityReference("sprk_workassignment", WorkAssignment)));
        rig.EmlArchive(("sprk_relatedmatter", MatterRef(NewMatter)));

        var answer = await rig.RefileAsync(RefileOf(rig.Caller(ReadAndAppendTo), ("sprk_regardingworkassignment", null)));

        answer.DocumentFilingUnfinished.Should().BeFalse();
        ShouldBeFiledOnlyTo(rig.Row(Eml), NewMatter);
        var (request, reparent) = rig.DocumentReparents.Should().ContainSingle().Subject;
        request.ExpectParentsUnchanged.Should().BeTrue();
        reparent.Should().NotBeNull();
        reparent!.ParentsUnchanged.Should().BeTrue("the same parent, in the same primary order");
        rig.Directory.Assignments.Should().NotContain(a => a.Id == Eml);
    }

    [Fact]
    public async Task ASecondaryMovedFromItsDirectColumnIntoItsRelatedTwin_BehindTheSamePrimary_IsWrittenAsMovingNoParent()
    {
        // R2-S5 for a secondary: the .eml holds the matter (the primary) and the project, both direct; the communication's
        // filing keeps the matter direct and puts the project in its related column. The primary order is unchanged. (Uac-r2
        // gate F1: the .eml follows C — both records are ones C was filed to before; C's change clears its work assignment.)
        var rig = new Rig();
        rig.Directory.WithOrdinaryRoot("sprk_workassignment", WorkAssignment);
        rig.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(NewMatter)), ("sprk_regardingproject", ProjectRef(Project)),
            ("sprk_regardingworkassignment", new EntityReference("sprk_workassignment", WorkAssignment)));
        rig.EmlArchive(("sprk_matter", MatterRef(NewMatter)), ("sprk_project", ProjectRef(Project)));

        var answer = await rig.RefileAsync(RefileOf(rig.Caller(ReadAndAppendTo), ("sprk_regardingworkassignment", null)));

        answer.DocumentFilingUnfinished.Should().BeFalse();
        ShouldBeFiledOnlyTo(rig.Row(Eml), NewMatter);
        Held(rig.Row(Eml), "sprk_relatedproject").Should().Be(Project);
        rig.Row(Eml).Attributes.ContainsKey("sprk_project").Should().BeFalse();
        var (request, reparent) = rig.DocumentReparents.Should().ContainSingle().Subject;
        request.ExpectParentsUnchanged.Should().BeTrue();
        reparent!.ParentsUnchanged.Should().BeTrue("the matter still governs, the project still follows it");
        rig.Directory.Assignments.Should().NotContain(a => a.Id == Eml);
    }

    [Fact]
    public async Task TheSameRecordsInANewPrimaryOrder_AreAnOrdinaryReFile_AndTheOwnerFollowsTheNewPrimary()
    {
        // Option A, condition 4: the .eml holds the project direct (it governs) and the matter related; the communication's
        // primary is the matter, which moves into its direct column ahead of the project. The same records, another governing
        // parent: not stated as moving no parent, so the owner follows the matter's business unit. (Uac-r2 gate F1: the .eml
        // follows C — both records are ones C was filed to before; C's change clears its work assignment.)
        var rig = new Rig();
        rig.Directory.WithOrdinaryRoot("sprk_workassignment", WorkAssignment);
        rig.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OtherUnitMatter)), ("sprk_regardingproject", ProjectRef(Project)),
            ("sprk_regardingworkassignment", new EntityReference("sprk_workassignment", WorkAssignment)));
        rig.EmlArchive(("sprk_project", ProjectRef(Project)), ("sprk_relatedmatter", MatterRef(OtherUnitMatter)));

        var answer = await rig.RefileAsync(RefileOf(rig.Caller(ReadAndAppendTo), ("sprk_regardingworkassignment", null)));

        answer.DocumentFilingUnfinished.Should().BeFalse();
        ShouldBeFiledOnlyTo(rig.Row(Eml), OtherUnitMatter);
        Held(rig.Row(Eml), "sprk_relatedproject").Should().Be(Project);
        var (request, reparent) = rig.DocumentReparents.Should().ContainSingle().Subject;
        request.ExpectParentsUnchanged.Should().BeFalse("the governing parent changes");
        reparent!.ParentsUnchanged.Should().BeFalse();
        rig.Directory.Assignments.Should().ContainSingle(a => a.Id == Eml)
            .Which.TeamId.Should().Be(OwnershipDirectory.CustomerChildTeam, "the owner follows the new primary's business unit");
    }

    [Fact]
    public async Task AChangeStatedToMoveNoParent_ThatChangesThePrimaryOrder_IsStillHeldByTheResolver()
    {
        // R2-S5's guard stays: a writer that states no parent moves while the primary order changes is held, nothing written.
        var rig = new Rig();
        rig.EmlArchive(("sprk_project", ProjectRef(Project)), ("sprk_relatedmatter", MatterRef(NewMatter)));
        var version = rig.Directory.Version("sprk_document", Eml);
        var written = false;

        var answer = await rig.Resolver.ReparentAsync(
            new RecordReparent
            {
                EntityLogicalName = "sprk_document",
                RecordId = Eml,
                ParentChanges = new Dictionary<string, EntityReference?>
                {
                    ["sprk_matter"] = MatterRef(NewMatter),
                    ["sprk_relatedmatter"] = null,
                    ["sprk_project"] = null,
                    ["sprk_relatedproject"] = ProjectRef(Project),
                },
                ExpectParentsUnchanged = true,
            },
            _ =>
            {
                written = true;
                return Task.CompletedTask;
            },
            CancellationToken.None);

        answer.IsRefused.Should().BeTrue();
        answer.Reason.Should().Be(RecordOwnershipResolver.ExpectedParentsUnchangedHeldReason);
        written.Should().BeFalse();
        rig.Directory.Version("sprk_document", Eml).Should().Be(version);
    }
}
