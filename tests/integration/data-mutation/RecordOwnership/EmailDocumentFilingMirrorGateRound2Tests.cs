// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 154, uac-r2 gate round 2 on 9499d6d1ae — "follows C" reads every filing link
//     of a document, not only the columns the mapping owns (F-1); a re-file with no person moves only the documents that held
//     exactly C's records before the write (the record-set ruling: equal, never empty) and those its marker lists (F-2, F-3); a marker SET that meets a newer version of C merges
//     with the marker C holds then, at most three times (F-4); the marker's prior keeps every record the pass itself wrote a
//     document to (K-a). Gate round 3: a pass with no person vouches only while C is filed as its own write left it (G-1); the
//     F-4 merge never revives pending ids after another re-file of C (K-1); a malformed marker met there is Critical (K-2).
//
// The REAL resolver, mirror, restamper and reconciler over EmailFilingMirrorWorld (Dataverse, the index queue and the caller's
// rights are the only doubles, ADR-038 §4).

using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingMirrorGateRound2Tests
{
    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;

    /// <summary>An email document of C filed to the old matter AND to a record of another kind.</summary>
    private static readonly Guid AlsoElsewhere = Guid.Parse("15415415-0000-4000-8000-000000000401");

    private static readonly Guid OtherRecord = Guid.Parse("15415415-0000-4000-8000-000000000402");

    /// <summary>A third ordinary matter (another re-file of C lands there while a pass runs).</summary>
    private static readonly Guid ThirdMatter = Guid.Parse("15415415-0000-4000-8000-000000000403");

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    private static EmailDocumentFilingPendingMarker.ParsedMarker StoredMarker(EmailFilingMirrorWorld world) =>
        EmailDocumentFilingPendingMarker.Parse(world.CommunicationRow.GetAttributeValue<string>(Marker));

    /// <summary>Every attempt to write <paramref name="documents"/> meets another writer's change first: they are never filed.</summary>
    private static void CannotBeFiled(EmailFilingMirrorWorld world, params Guid[] documents) =>
        world.BeforeDocumentWrite = id =>
        {
            if (documents.Contains(id))
                ChangeDocument(world, id);
        };

    private static void ChangeDocument(EmailFilingMirrorWorld world, Guid id) =>
        world.Directory.Write(
            "sprk_document", id, new Dictionary<string, object?> { ["sprk_documentdescription"] = Guid.NewGuid().ToString() });

    private static IEnumerable<(string Entity, Guid Id, string Version, Dictionary<string, object> Fields, bool Applied)> MarkerSets(
        EmailFilingMirrorWorld world) =>
        world.Directory.ConditionalWrites.Where(w =>
            w.Entity == "sprk_communication" && w.Fields.TryGetValue(Marker, out var value) && value is string);

    /// <summary>A marker C holds, as the mirror writes it.</summary>
    private static string MarkerOf(Guid[] prior, Guid[] pending) => EmailDocumentFilingPendingMarker.Serialize(
        new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), prior.Select(MatterRef), pending).Value!;

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // F-1: every filing link counts
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    public static TheoryData<string, string, bool> OtherFilingLinks => new()
    {
        { "sprk_relatedagreement", "sprk_agreement", true },
        { "sprk_relatedagreement", "sprk_agreement", false },
        { "sprk_relatedtodo", "sprk_todo", true },
        { "sprk_relatedtodo", "sprk_todo", false },
        { "sprk_canonicaldocument", "sprk_document", true },
        { "sprk_canonicaldocument", "sprk_document", false },
    };

    [Theory]
    [MemberData(nameof(OtherFilingLinks))]
    public async Task ADocumentAlsoFiledThroughALinkTheMappingDoesNotOwn_DoesNotFollow_AndIsNeverWritten(
        string column, string table, bool byAPerson)
    {
        // F-1: D is filed to matter A and to G (an agreement, a to-do, or its canonical document). C moves A → B. G is not a record
        // C was filed to before the move, so D was filed on its own: it keeps A and G, with no write.
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        world.Document(AlsoElsewhere,
            EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef), ("sprk_matter", MatterRef(OldMatter)),
            (column, new EntityReference(table, OtherRecord)));
        var version = world.Directory.Version("sprk_document", AlsoElsewhere);

        var answer = await world.RefileAsync(MoveTo(NewMatter, byAPerson ? world.Caller(ReadAndAppendTo) : null));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.EmailDocumentsFiledOnTheirOwn.Should().Equal(AlsoElsewhere);
        Held(world.Row(AlsoElsewhere), "sprk_matter").Should().Be(OldMatter);
        Held(world.Row(AlsoElsewhere), column).Should().Be(OtherRecord);
        world.Directory.Version("sprk_document", AlsoElsewhere).Should().Be(version, "no write of any kind reaches the document");
        world.DocumentWrites.Should().NotContain(w => w.Id == AlsoElsewhere);
        foreach (var document in EmailDocuments)
            Held(world.Row(document), "sprk_matter").Should().Be(NewMatter, "the documents that follow C still move");

        // The link is read with the documents (the world answers every column; Dataverse answers only those asked for).
        world.AppOnly.Invocations
            .Where(i => i.Method.Name == "RetrieveMultipleAsync")
            .Select(i => (QueryExpression)i.Arguments[0])
            .Where(q => q.EntityName == "sprk_document" && !q.ColumnSet.AllColumns
                        && q.Criteria.Conditions.Any(c => c.AttributeName is "sprk_relatedcommunication" or "sprk_parentdocument"))
            .Should().NotBeEmpty()
            .And.OnlyContain(q => q.ColumnSet.Columns.Contains(column));
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // F-2: a pass with no person and no marker moves only what held C's filing before the write
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task APersonWhoMayNotWriteADocument_LeavesIt_AndALaterReFileWithNoPersonDoesNotLaunderIt()
    {
        // F-2: P re-files C (adds project X, keeps matter A) and lacks Write on D (the attachment), so D stays on A with no
        // marker. A later re-file with no person moves C A → B: C's prior filing {A, X} covers D, but D did not hold C's filing
        // ({A direct, X related}) before that write, and no marker lists it. D is left where it is, with no write.
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        var first = await world.RefileAsync(
            RefileOf(world.Caller(ReadAndAppendTo, null, Attachment), ("sprk_regardingproject", ProjectRef(Project))));
        first.DocumentFilingUnfinished.Should().BeFalse();
        first.EmailDocumentsNotWritable.Should().Equal(Attachment);
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull("a document the person may not write is never pending");
        var version = world.Directory.Version("sprk_document", Attachment);

        var answer = await world.RefileAsync(MoveTo(NewMatter));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        Held(world.Row(Attachment), "sprk_matter").Should().Be(OldMatter, "no person vouched for it");
        world.Row(Attachment).Attributes.ContainsKey("sprk_relatedproject").Should().BeFalse();
        world.Directory.Version("sprk_document", Attachment).Should().Be(version, "no write of any kind reaches the document");
        answer.EmailDocumentsNotMovedWithoutPerson.Should().Equal(Attachment);
        answer.EmailDocumentsFiledOnTheirOwn.Should().BeEmpty();
        foreach (var document in new[] { Eml, SavedAttachment })
        {
            Held(world.Row(document), "sprk_matter").Should().Be(NewMatter, "a document on C's filing before the write follows it");
            Held(world.Row(document), "sprk_relatedproject").Should().Be(Project);
        }

        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull("nothing it may move is pending");
        world.MirrorLog.Entries.Should().Contain(e =>
            e.Level == LogLevel.Information && e.Message.Contains("re-file with no person") && e.Message.Contains(Attachment.ToString()));
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // F-3: a pass with no person and a valid marker also moves what held C's filing before the write
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AReFileWithNoPerson_OverAMarker_MovesThePendingDocuments_AndTheDocumentsOnCsFilingBeforeTheWrite()
    {
        // F-3: C is on B (the new matter) with the .eml pending on A. The attachments are on B. An inbound re-file adds project
        // X: the .eml moves (pending), and so do the attachments (aligned with C's filing before the write) — not skipped.
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(NewMatter)), (Marker, (object)MarkerOf([OldMatter], [Eml])));
        world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        world.Document(Attachment, EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef), ("sprk_matter", MatterRef(NewMatter)));
        world.Document(SavedAttachment,
            ("sprk_parentdocument", new EntityReference("sprk_document", Eml)), ("sprk_matter", MatterRef(NewMatter)));

        var answer = await world.RefileAsync(RefileOf(null, ("sprk_regardingproject", ProjectRef(Project))));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        answer.EmailDocumentsNotMovedWithoutPerson.Should().BeEmpty();
        foreach (var document in EmailDocuments)
        {
            Held(world.Row(document), "sprk_matter").Should().Be(NewMatter);
            Held(world.Row(document), "sprk_relatedproject").Should().Be(Project, "every document vouched for takes C's new filing");
        }

        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // F-4: a marker SET that meets a newer version of C merges, and tries again (bounded)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AMarkerSetThatMeetsANewerVersion_ReReadsTheMarker_AndWritesTheMerge()
    {
        // The attachment cannot be moved, so C is marked with it. Just before that write, another writer marks C itself (another
        // prior record, another pending document): the set conflicts once, then writes the union of both.
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        CannotBeFiled(world, Attachment);
        var theirs = EmailDocumentFilingPendingMarker.Serialize(
            new DateTime(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc), [ProjectRef(OtherProject)], [HandLinked]).Value!;
        var conflicts = 0;
        world.BeforeMarkerWrite = () =>
        {
            if (conflicts++ == 0)
                world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?> { [Marker] = theirs });
        };

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.DocumentFilingUnfinished.Should().BeTrue();
        MarkerSets(world).Select(w => w.Applied).Should().Equal(false, true);
        var stored = StoredMarker(world);
        stored.State.Should().Be(EmailDocumentFilingPendingMarker.MarkerState.Valid);
        stored.Overflow.Should().BeFalse();
        stored.Pending.Should().BeEquivalentTo(new[] { Attachment, HandLinked }, "the pending lists are unioned");
        stored.Prior.Select(r => r.Id).Should().Contain(new[] { OldMatter, OtherProject }, "the priors are unioned");
    }

    [Fact]
    public async Task AMarkerSetThatAlwaysMeetsANewerVersion_StopsAfterThreeAttempts_LogsCritical_AndIsUnfinished()
    {
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        CannotBeFiled(world, Attachment);
        world.BeforeMarkerWrite = () => world.Directory.Write(
            "sprk_communication", CommunicationId, new Dictionary<string, object?> { ["sprk_subject"] = Guid.NewGuid().ToString() });

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.DocumentFilingUnfinished.Should().BeTrue("the attachment is still pending");
        MarkerSets(world).Select(w => w.Applied).Should().Equal(false, false, false);
        world.MarkerWrites.Should().BeEmpty();
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
        world.MirrorLog.Entries.Should().Contain(e =>
            e.Level == LogLevel.Critical && e.Message.Contains("changed each time") && e.Message.Contains(CommunicationId.ToString()));
    }

    [Fact]
    public async Task AMarkerSetThatMeetsAMalformedMarkerWrittenMeanwhile_NeverOverwritesIt_AndLogsCriticalWithThePendingIds()
    {
        const string malformed = "{\"since\":\"not a time\"";
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        CannotBeFiled(world, Attachment);
        var conflicts = 0;
        world.BeforeMarkerWrite = () =>
        {
            if (conflicts++ == 0)
                world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?> { [Marker] = malformed });
        };

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.DocumentFilingUnfinished.Should().BeTrue();
        MarkerSets(world).Should().ContainSingle().Which.Applied.Should().BeFalse();
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().Be(malformed);
        // Uac-r2 gate K-2: CRITICAL, naming the documents this pass left pending (named nowhere else).
        world.MirrorLog.Entries.Should().Contain(e =>
            e.Level == LogLevel.Critical && e.Message.Contains("not overwritten") && e.Message.Contains(Attachment.ToString()));
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // K-a: the marker's prior keeps every record the pass itself wrote a document to
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ADocumentLeftPendingAfterAConcurrentReFile_StaysPending_AndTheRetryWithNoPersonMovesIt()
    {
        // A person moves C A → B. The pass moves the .eml to B; then another re-file of C lands on a third matter T, and from then
        // on the .eml cannot be written: it is left pending, holding B — a record C was filed to only between the two re-files.
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        world.Directory.WithOrdinaryRoot("sprk_matter", ThirdMatter);
        var concurrentReFile = false;
        world.BeforeDocumentWrite = id =>
        {
            if (id == Attachment && !concurrentReFile)
            {
                concurrentReFile = true;
                var fields = new Dictionary<string, object?> { ["sprk_regardingmatter"] = MatterRef(ThirdMatter) };
                world.Directory.Write("sprk_communication", CommunicationId, fields);
                world.Stamps.Set("sprk_communication", CommunicationId, "sprk_regardingmatter", MatterRef(ThirdMatter));
                world.Shares.Set("sprk_communication", CommunicationId, "sprk_regardingmatter", MatterRef(ThirdMatter));
            }
            else if (id == Eml && concurrentReFile)
            {
                ChangeDocument(world, id);
            }
        };

        var first = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        first.DocumentFilingUnfinished.Should().BeTrue();
        Held(world.Row(Eml), "sprk_matter").Should().Be(NewMatter);
        var marker = StoredMarker(world);
        marker.Pending.Should().Equal(Eml);
        marker.Prior.Select(r => r.Id).Should().Contain(NewMatter, "the pass itself wrote the .eml to it");

        // The retry with no person (an inbound re-file that adds a project): the .eml still follows C, and moves.
        world.BeforeDocumentWrite = null;
        var retry = await world.RefileAsync(RefileOf(null, ("sprk_regardingproject", ProjectRef(Project))));

        retry.DocumentFilingUnfinished.Should().BeFalse();
        retry.EmailDocumentsFiledOnTheirOwn.Should().BeEmpty();
        Held(world.Row(Eml), "sprk_matter").Should().Be(ThirdMatter);
        Held(world.Row(Eml), "sprk_relatedproject").Should().Be(Project);
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // F-2, record-set ruling: vouched means the document's records EQUAL C's records before the write (never empty)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ALegacyAttachment_WithCsGoverningMatterInItsRelatedColumn_IsVouched_AndMovesIntoTheCreatePathColumns()
    {
        // Must fire: C on the old matter (its governing record, in the direct lookup of its documents). The attachments hold it in
        // sprk_relatedmatter (the legacy shape): the same record set, so a re-file with no person moves them — the governing
        // record into the direct lookup, the related value cleared.
        var world = new EmailFilingMirrorWorld();
        var onTheOldMatter = ("sprk_relatedmatter", (object)MatterRef(OldMatter));
        world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        world.Document(Attachment, EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef), onTheOldMatter);
        world.Document(SavedAttachment, ("sprk_parentdocument", new EntityReference("sprk_document", Eml)), onTheOldMatter);

        var answer = await world.RefileAsync(MoveTo(NewMatter));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        answer.EmailDocumentsNotMovedWithoutPerson.Should().BeEmpty();
        foreach (var document in EmailDocuments)
        {
            Held(world.Row(document), "sprk_matter").Should().Be(NewMatter, "the governing record goes to the direct lookup");
            world.Row(document).Attributes.ContainsKey("sprk_relatedmatter").Should().BeFalse("the legacy related value is cleared");
        }
    }

    [Fact]
    public async Task ADocumentFiledToMoreRecordsThanC_ASuperset_IsNotVouched_AndStays()
    {
        // Must not fire: D holds {A, X}; C held {A} before the write. X is in the marker's prior, so D follows C — but its records
        // are a superset of C's, so no person vouched for it.
        var world = new EmailFilingMirrorWorld();
        var marker = EmailDocumentFilingPendingMarker.Serialize(
            new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), [MatterRef(OldMatter), ProjectRef(Project)], []).Value!;
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(OldMatter)), (Marker, (object)marker));
        world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        world.Document(AlsoElsewhere,
            EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef), ("sprk_matter", MatterRef(OldMatter)),
            ("sprk_relatedproject", ProjectRef(Project)));
        var version = world.Directory.Version("sprk_document", AlsoElsewhere);

        var answer = await world.RefileAsync(MoveTo(NewMatter));

        answer.EmailDocumentsNotMovedWithoutPerson.Should().Equal(AlsoElsewhere);
        Held(world.Row(AlsoElsewhere), "sprk_matter").Should().Be(OldMatter);
        world.Directory.Version("sprk_document", AlsoElsewhere).Should().Be(version, "no write of any kind reaches the document");
        Held(world.Row(Eml), "sprk_matter").Should().Be(NewMatter, "a document on exactly C's records moves");
    }

    [Fact]
    public async Task ADocumentAlsoFiledToAnAgreement_OnAPassWithNoPerson_Stays()
    {
        // Must not fire: D holds {A, G (an agreement)}; C held {A}. Not equal (and G was never C's), so D stays.
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        world.Document(AlsoElsewhere,
            EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef), ("sprk_matter", MatterRef(OldMatter)),
            ("sprk_relatedagreement", new EntityReference("sprk_agreement", OtherRecord)));
        var version = world.Directory.Version("sprk_document", AlsoElsewhere);

        var answer = await world.RefileAsync(MoveTo(NewMatter));

        Held(world.Row(AlsoElsewhere), "sprk_matter").Should().Be(OldMatter);
        world.Directory.Version("sprk_document", AlsoElsewhere).Should().Be(version);
        answer.EmailDocumentsFiledOnTheirOwn.Should().Equal(AlsoElsewhere);
    }

    [Fact]
    public async Task AnUnfiledDocument_WhenCWasSuggestedBefore_IsNotVouched_OnAPassWithNoPerson()
    {
        // Must not fire: an empty record set is never vouched. C was Suggested on the old matter (no targets); an app-context
        // writer confirms it with a new matter. The unfiled document follows C (Suggested before) but no person vouched for it.
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)));
        world.Document(AlsoElsewhere, EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef));
        var version = world.Directory.Version("sprk_document", AlsoElsewhere);

        var answer = await world.Resolver.ReparentAsync(
            MoveTo(NewMatter),
            _ =>
            {
                world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
                {
                    ["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Resolved),
                    ["sprk_regardingmatter"] = MatterRef(NewMatter),
                });
                world.Stamps.Set("sprk_communication", CommunicationId, "sprk_regardingmatter", MatterRef(NewMatter));
                world.Shares.Set("sprk_communication", CommunicationId, "sprk_regardingmatter", MatterRef(NewMatter));
                return Task.CompletedTask;
            },
            CancellationToken.None);

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.EmailDocumentsNotMovedWithoutPerson.Should().Equal(AlsoElsewhere);
        world.Row(AlsoElsewhere).Attributes.ContainsKey("sprk_matter").Should().BeFalse();
        world.Directory.Version("sprk_document", AlsoElsewhere).Should().Be(version);
    }

    [Fact]
    public async Task AnUnfiledDocument_WhenCWasFiledToNothingBefore_IsNotVouched_OnAPassWithNoPerson()
    {
        // Must not fire: C had no records before the write (an empty set is never vouched); an app-context writer files it.
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication();
        world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?> { ["sprk_regardingmatter"] = null });
        world.Stamps.Set("sprk_communication", CommunicationId, "sprk_regardingmatter", null);
        world.Shares.Set("sprk_communication", CommunicationId, "sprk_regardingmatter", null);
        world.Document(AlsoElsewhere, EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef));
        var version = world.Directory.Version("sprk_document", AlsoElsewhere);

        var answer = await world.RefileAsync(MoveTo(NewMatter));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.EmailDocumentsNotMovedWithoutPerson.Should().Equal(AlsoElsewhere);
        world.Row(AlsoElsewhere).Attributes.ContainsKey("sprk_matter").Should().BeFalse();
        world.Directory.Version("sprk_document", AlsoElsewhere).Should().Be(version);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // G-1: a concurrent re-file of C ends the vouching of a pass with no person
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// An inbound writer N (no person) moves C from the old matter to the new one. Before N's write lands, person P's re-file
    /// adds project X (<paramref name="interleaved"/>); P could not write the attachment, so it stayed on the old matter.
    /// </summary>
    private static Task<RecordOwnerResolution> InboundMoveAsync(EmailFilingMirrorWorld world, bool interleaved) =>
        world.Resolver.ReparentAsync(
            MoveTo(NewMatter),
            _ =>
            {
                var fields = new Dictionary<string, object?> { ["sprk_regardingmatter"] = MatterRef(NewMatter) };
                if (interleaved)
                    fields["sprk_regardingproject"] = ProjectRef(Project);
                world.Directory.Write("sprk_communication", CommunicationId, fields);
                foreach (var (column, value) in fields)
                {
                    world.Stamps.Set("sprk_communication", CommunicationId, column, value);
                    world.Shares.Set("sprk_communication", CommunicationId, column, value);
                }

                return Task.CompletedTask;
            },
            CancellationToken.None);

    [Fact]
    public async Task AnInterleavedReFileOfC_EndsTheVouching_TheDocumentStays_WithNoWrite()
    {
        // Must fire: N's before-records are {A}, and D is on {A}; but C is now {B, X} — not the {B} N's own write left. D would
        // gain X, which P was refused. Nothing vouched-only moves; D keeps its version and is reported, never pending.
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        var version = world.Directory.Version("sprk_document", Attachment);

        var answer = await InboundMoveAsync(world, interleaved: true);

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse("nothing is pending: the documents are left, not unfinished");
        world.Directory.Version("sprk_document", Attachment).Should().Be(version, "no write of any kind reaches the document");
        Held(world.Row(Attachment), "sprk_matter").Should().Be(OldMatter);
        world.Row(Attachment).Attributes.ContainsKey("sprk_relatedproject").Should().BeFalse();
        world.DocumentWrites.Should().BeEmpty();
        answer.EmailDocumentsNotMovedWithoutPerson.Should().BeEquivalentTo(EmailDocuments);
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
        world.MirrorLog.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("re-filed again"));
    }

    [Fact]
    public async Task Control_WithNoInterleavedReFile_TheVouchedDocumentsMove()
    {
        var world = new EmailFilingMirrorWorld().StandardDocuments();

        var answer = await InboundMoveAsync(world, interleaved: false);

        answer.DocumentFilingUnfinished.Should().BeFalse();
        answer.EmailDocumentsNotMovedWithoutPerson.Should().BeEmpty();
        foreach (var document in EmailDocuments)
            Held(world.Row(document), "sprk_matter").Should().Be(NewMatter);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // K-1: the F-4 merge never revives pending ids after another re-file of C decided
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AMarkerSetThatMeetsAnotherReFileThatClearedTheMarker_DoesNotReviveIt_AndIsUnfinished()
    {
        // Our pass leaves the attachment pending; just before its marker set lands, a person's re-file of C (adding project X)
        // lands and its pass clears the marker. Our retry re-reads C: its filing is not the one our pass targeted, so our pending
        // ids are not merged — the marker stays absent.
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        CannotBeFiled(world, Attachment);
        var otherReFile = false;
        world.BeforeMarkerWrite = () =>
        {
            if (otherReFile)
                return;
            otherReFile = true;
            world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
            {
                ["sprk_regardingproject"] = ProjectRef(Project),
                [Marker] = null,
            });
        };

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.DocumentFilingUnfinished.Should().BeTrue();
        MarkerSets(world).Should().ContainSingle().Which.Applied.Should().BeFalse("the retry writes nothing");
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull("the other pass's decision stands");
        world.MirrorLog.Entries.Should().Contain(e =>
            e.Level == LogLevel.Warning && e.Message.Contains("not merged") && e.Message.Contains(Attachment.ToString())
            && e.Message.Contains(CommunicationId.ToString()));
    }
}
