// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 part 2C (uac-r2 conditions f-i, m; owner rulings 2026-12-06 "fill empty
//     only" and "hand-linked documents never follow") — EmailDocumentFilingMirror.BackfillAsync fills an email communication's
//     documents that are filed to NO record with C's filing, reshapes one filed to exactly C's records, leaves the rest, and never
//     writes a hand-linked (LinkedOnly) document. It writes through the mirror's own per-document write, calls the ONE classifier,
//     and in report mode writes nothing.
//
// The REAL resolver, mirror, restamper and reconciler over EmailFilingMirrorWorld (Dataverse, the index queue and the caller's
// rights are the only doubles, ADR-038 §4); one test stands a decorator in front of the resolver to make the core answer with an
// outcome the backfill must count.

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingMirrorBackfillTests
{
    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    private static (string, object) LinkedToC => ("sprk_relatedcommunication", CommunicationRef);

    private static (string, object) SourceType(int value) => ("sprk_sourcetype", new OptionSetValue(value));

    private static EntityReference EmlRef => new("sprk_document", Eml);

    /// <summary>C filed to <see cref="NewMatter"/>, its .eml, an attachment and a saved child filed to NOTHING, and a document
    /// hand-linked to it (no email source type), also filed to nothing.</summary>
    private static EmailFilingMirrorWorld EmptyFiledWorld(params (string Column, object Value)[] communicationColumns)
    {
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(communicationColumns.Append(("sprk_regardingmatter", MatterRef(NewMatter))).ToArray());
        world.EmlArchive();
        world.Document(Attachment, EmailAttachmentSource, LinkedToC);
        world.Document(SavedAttachment, ("sprk_parentdocument", EmlRef));
        world.Document(HandLinked, LinkedToC);
        return world;
    }

    /// <summary>Every write attempt the world is asked for from now on (each one then throws).</summary>
    private static List<string> ThrowOnAnyWrite(EmailFilingMirrorWorld world)
    {
        var attempts = new List<string>();
        world.AppOnly
            .Setup(e => e.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, Dictionary<string, object> _, CancellationToken _) =>
            {
                attempts.Add($"UpdateAsync {table} {id}");
                throw new InvalidOperationException("Test: a write was attempted.");
            });
        world.AppOnly
            .Setup(e => e.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string _, Dictionary<string, object> _, CancellationToken _) =>
            {
                attempts.Add($"UpdateIfRowVersionMatchesAsync {table} {id}");
                throw new InvalidOperationException("Test: a write was attempted.");
            });
        return attempts;
    }

    private static void ShouldBeUntouched(EmailFilingMirrorWorld world, Guid document, long version)
    {
        world.Directory.Version("sprk_document", document).Should().Be(version, "no write of any kind reaches the document");
        world.DocumentWrites.Should().NotContain(w => w.Id == document);
        world.Directory.ConditionalWrites.Should().NotContain(w => w.Id == document);
        world.Directory.Assignments.Should().NotContain(a => a.Id == document, "no team-ownership move");
        world.Stamps.AccessPermissionWrites.Should().NotContain(w => w.Id == document, "no restamp");
        world.Indexing.Verify(
            i => i.RefreshRefiledDocumentIndexAsync(
                It.Is<RefiledDocumentIndexRequest>(r => r.DocumentId == document), It.IsAny<CancellationToken>()),
            Times.Never, "no index job");
    }

    private static EmailDocumentBackfillFact FactOf(EmailDocumentBackfillResult result, Guid document) =>
        result.Documents.Single(d => d.DocumentId == document);

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // f/g: fill empty; report mode counts and writes nothing
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Apply_FillsAnEmptyFiledArchiveAttachmentAndChild_ButNotTheHandLinkedDocument()
    {
        var world = EmptyFiledWorld();
        var handLinkedVersion = world.Directory.Version("sprk_document", HandLinked);
        var communicationVersion = world.Directory.Version("sprk_communication", CommunicationId);
        var ownerBefore = EmailDocuments.ToDictionary(d => d, d => Held(world.Row(d), "ownerid"));

        var result = await world.NewMirror().BackfillAsync(CommunicationId, apply: true, CancellationToken.None);

        result.Skipped.Should().Be(BackfillSkipReason.None);
        result.Applied.Should().BeTrue();
        result.Filled.Should().Be(3);
        result.LinkedOnly.Should().Be(1);
        result.Failed.Should().Be(0);
        FactOf(result, Eml).Class.Should().Be(EmailDocumentClass.Archive);
        FactOf(result, Eml).IsEml.Should().BeTrue();
        FactOf(result, Attachment).Class.Should().Be(EmailDocumentClass.EmailAttachment);
        FactOf(result, Attachment).IsEml.Should().BeFalse();
        FactOf(result, SavedAttachment).Class.Should().Be(EmailDocumentClass.ArchiveChild);
        FactOf(result, HandLinked).Outcome.Should().Be(BackfillDocumentOutcome.LinkedOnly);
        foreach (var document in EmailDocuments)
        {
            Held(world.Row(document), "sprk_matter").Should().Be(NewMatter, "C's governing matter, in the direct lookup");
            FactOf(result, document).Outcome.Should().Be(BackfillDocumentOutcome.Filled);
            FactOf(result, document).TargetColumn.Should().Be("sprk_matter");
            FactOf(result, document).TargetRecordId.Should().Be(NewMatter);
            FactOf(result, document).TargetTable.Should().Be("sprk_matter");
            FactOf(result, document).ColumnsChanged.Should().Equal("sprk_matter");
            FactOf(result, document).SetsRelatedServiceRequest.Should().BeFalse();
            FactOf(result, document).OwnerChange.Should().Be(
                Held(world.Row(document), "ownerid") == ownerBefore[document] ? BackfillOwnerChange.Unchanged : BackfillOwnerChange.Changed,
                "apply mode reads the owner before and after the write");
        }

        ShouldBeUntouched(world, HandLinked, handLinkedVersion);
        Held(world.Row(HandLinked), "sprk_matter").Should().BeNull("a hand-linked document is never filled, though it is empty");
        world.DocumentWrites.Select(w => w.Id).Should().BeEquivalentTo(EmailDocuments);
        world.MarkerWrites.Should().BeEmpty("the backfill never writes C's marker");
        world.Directory.Version("sprk_communication", CommunicationId).Should().Be(communicationVersion, "the backfill never writes C");
        world.Indexing.Verify(
            i => i.RefreshRefiledDocumentIndexAsync(It.IsAny<RefiledDocumentIndexRequest>(), It.IsAny<CancellationToken>()),
            Times.Exactly(3));
    }

    [Fact]
    public async Task Report_CountsWhatWouldBeFilled_AndWritesNothing_NotEvenARestampOrAnIndexJob()
    {
        var world = EmptyFiledWorld();
        var attempts = ThrowOnAnyWrite(world);

        var result = await world.NewMirror().BackfillAsync(CommunicationId, apply: false, CancellationToken.None);

        result.Applied.Should().BeFalse();
        result.WouldFill.Should().Be(3);
        result.LinkedOnly.Should().Be(1);
        result.Filled.Should().Be(0);
        result.Failed.Should().Be(0, "a write attempt would be swallowed as a failure: none was made");
        attempts.Should().BeEmpty("report mode writes nothing");
        world.DocumentWrites.Should().BeEmpty();
        world.MarkerWrites.Should().BeEmpty();
        world.Directory.ConditionalWrites.Should().BeEmpty();
        world.Directory.Assignments.Should().BeEmpty();
        world.Stamps.AccessPermissionWrites.Should().BeEmpty("no restamp");
        world.Indexing.Verify(
            i => i.RefreshRefiledDocumentIndexAsync(It.IsAny<RefiledDocumentIndexRequest>(), It.IsAny<CancellationToken>()),
            Times.Never, "no index job");
        foreach (var document in EmailDocuments)
        {
            FactOf(result, document).Outcome.Should().Be(BackfillDocumentOutcome.WouldFill);
            FactOf(result, document).ColumnsChanged.Should().Equal("sprk_matter");
            FactOf(result, document).OwnerChange.Should().Be(BackfillOwnerChange.Unknown, "the owner decision cannot be asked without its write");
            Held(world.Row(document), "sprk_matter").Should().BeNull();
        }
    }

    [Fact]
    public async Task ADocumentFiledElsewhere_IsLeft_AnEqualOneIsLeftEqual_AndOneHoldingCsRecordsInOtherColumnsIsReshaped()
    {
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)));
        world.EmlArchive(("sprk_matter", MatterRef(NewMatter)));
        world.Document(Attachment, EmailAttachmentSource, LinkedToC, ("sprk_relatedmatter", MatterRef(NewMatter)));
        world.Document(SavedAttachment, ("sprk_parentdocument", EmlRef), ("sprk_project", ProjectRef(OtherProject)));
        var elsewhereVersion = world.Directory.Version("sprk_document", SavedAttachment);
        var equalVersion = world.Directory.Version("sprk_document", Eml);

        var report = await world.NewMirror().BackfillAsync(CommunicationId, apply: false, CancellationToken.None);

        FactOf(report, Eml).Outcome.Should().Be(BackfillDocumentOutcome.LeftEqual);
        FactOf(report, Attachment).Outcome.Should().Be(BackfillDocumentOutcome.WouldReshape);
        FactOf(report, Attachment).ColumnsChanged.Should().BeEquivalentTo("sprk_matter", "sprk_relatedmatter");
        FactOf(report, SavedAttachment).Outcome.Should().Be(BackfillDocumentOutcome.LeftFiled);
        world.DocumentWrites.Should().BeEmpty();

        var applied = await world.NewMirror().BackfillAsync(CommunicationId, apply: true, CancellationToken.None);

        FactOf(applied, Attachment).Outcome.Should().Be(BackfillDocumentOutcome.Reshaped);
        Held(world.Row(Attachment), "sprk_matter").Should().Be(NewMatter, "the create-path shape: the governing record in the direct lookup");
        Held(world.Row(Attachment), "sprk_relatedmatter").Should().BeNull("the stale related value is cleared");
        applied.Reshaped.Should().Be(1);
        applied.LeftEqual.Should().Be(1);
        applied.LeftFiled.Should().Be(1);
        ShouldBeUntouched(world, SavedAttachment, elsewhereVersion);
        ShouldBeUntouched(world, Eml, equalVersion);
        Held(world.Row(SavedAttachment), "sprk_project").Should().Be(OtherProject, "a document filed elsewhere is never written");
        world.DocumentWrites.Should().ContainSingle(w => w.Id == Attachment);
    }

    [Fact]
    public async Task ADocumentFiledToASubsetOfCsRecords_IsLeftFiled_NotReshaped()
    {
        // C: matter + project. The attachment holds only the matter: its record set is not C's, so it is "filed elsewhere" (the
        // owner's ruling is fill EMPTY only), never topped up.
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)), ("sprk_regardingproject", ProjectRef(Project)));
        world.Document(Attachment, EmailAttachmentSource, LinkedToC, ("sprk_matter", MatterRef(NewMatter)));

        var result = await world.NewMirror().BackfillAsync(CommunicationId, apply: true, CancellationToken.None);

        FactOf(result, Attachment).Outcome.Should().Be(BackfillDocumentOutcome.LeftFiled);
        world.DocumentWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task AFillThatFilesTheServiceRequestToo_SaysSoInItsFact()
    {
        var serviceRequest = Guid.Parse("15415415-0000-4000-8000-000000000a01");
        var world = new EmailFilingMirrorWorld();
        world.Directory.WithRecord("sprk_servicerequest", serviceRequest, OwnershipDirectory.ChildBu, owningTeam: OwnershipDirectory.ChildTeam);
        world.Stamps.Add("sprk_servicerequest", serviceRequest, ("sprk_accesspermission", new OptionSetValue(Standard)));
        world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(NewMatter)),
            ("sprk_regardingservicerequest", new EntityReference("sprk_servicerequest", serviceRequest)));
        world.Document(Attachment, EmailAttachmentSource, LinkedToC);

        var result = await world.NewMirror().BackfillAsync(CommunicationId, apply: false, CancellationToken.None);

        FactOf(result, Attachment).SetsRelatedServiceRequest.Should().BeTrue();
        FactOf(result, Attachment).ColumnsChanged.Should().BeEquivalentTo("sprk_matter", "sprk_relatedservicerequest");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Skipped, counted, nothing written
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ASuggestedC_IsSkipped_AndNothingIsWritten()
    {
        var world = EmptyFiledWorld(("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)));
        var attempts = ThrowOnAnyWrite(world);

        var result = await world.NewMirror().BackfillAsync(CommunicationId, apply: true, CancellationToken.None);

        result.Skipped.Should().Be(BackfillSkipReason.Suggested);
        result.Documents.Should().BeEmpty();
        attempts.Should().BeEmpty();
    }

    [Fact]
    public async Task ANonEmailC_IsSkipped_AndNothingIsWritten()
    {
        var world = EmptyFiledWorld(("sprk_communicationtype", new OptionSetValue((int)CommunicationType.TeamsMessage)));
        var attempts = ThrowOnAnyWrite(world);

        var result = await world.NewMirror().BackfillAsync(CommunicationId, apply: true, CancellationToken.None);

        result.Skipped.Should().Be(BackfillSkipReason.NotEmail);
        result.Documents.Should().BeEmpty();
        attempts.Should().BeEmpty();
    }

    [Fact]
    public async Task AnInvoiceSubmissionC_IsSkipped_AndNothingIsWritten()
    {
        var world = EmptyFiledWorld();
        world.Document(Guid.Parse("15415415-0000-4000-8000-000000000a02"),
            EmailAttachmentSource, LinkedToC, (InheritedAccessPermission.SubmissionMarkerColumn, true));
        var attempts = ThrowOnAnyWrite(world);

        var result = await world.NewMirror().BackfillAsync(CommunicationId, apply: true, CancellationToken.None);

        result.Skipped.Should().Be(BackfillSkipReason.Submission);
        result.Documents.Should().BeEmpty();
        attempts.Should().BeEmpty();
    }

    [Fact]
    public async Task AMarkedC_IsSkipped_AsTheRetryJobsWork_AndItsMarkerIsNotTouched()
    {
        var marker = EmailDocumentFilingPendingMarker.Serialize(
            new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), [MatterRef(OldMatter)], [Eml]).Value!;
        var world = EmptyFiledWorld((Marker, marker));
        var attempts = ThrowOnAnyWrite(world);

        var result = await world.NewMirror().BackfillAsync(CommunicationId, apply: true, CancellationToken.None);

        result.Skipped.Should().Be(BackfillSkipReason.Marker);
        result.Documents.Should().BeEmpty();
        attempts.Should().BeEmpty();
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().Be(marker);
    }

    [Fact]
    public async Task AListingOverTheCap_IsUnfinished_NeverAPartlyAppliedPrefix()
    {
        var world = EmptyFiledWorld();
        var attempts = ThrowOnAnyWrite(world);
        world.AppOnly
            .Setup(e => e.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult(new EntityCollection([new Entity("sprk_document", Guid.NewGuid())]) { MoreRecords = true }));

        var result = await world.NewMirror().BackfillAsync(CommunicationId, apply: true, CancellationToken.None);

        result.ListingTooLarge.Should().BeTrue();
        result.Documents.Should().BeEmpty("nothing was decided for C");
        attempts.Should().BeEmpty();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Hand-linked (uac-r2): never written, in apply mode too; the backfill's set is a subset of the mirror's listing
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData(null)]
    [InlineData(659490001)]
    [InlineData(659490002)]
    [InlineData(659490099)]
    public async Task ADirectlyLinkedDocumentWithAnySourceTypeButTheTwoEmailOnes_IsLinkedOnly_AndUnwritten_EvenWhenEmptyFiled(int? sourceType)
    {
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)));
        var linked = Guid.Parse("15415415-0000-4000-8000-000000000a03");
        world.Document(linked, sourceType is { } value ? [LinkedToC, SourceType(value)] : [LinkedToC]);
        var version = world.Directory.Version("sprk_document", linked);

        var result = await world.NewMirror().BackfillAsync(CommunicationId, apply: true, CancellationToken.None);

        FactOf(result, linked).Outcome.Should().Be(BackfillDocumentOutcome.LinkedOnly);
        FactOf(result, linked).Class.Should().Be(EmailDocumentClass.LinkedOnly);
        result.LinkedOnly.Should().Be(1);
        ShouldBeUntouched(world, linked, version);
        Held(world.Row(linked), "sprk_matter").Should().BeNull();
    }

    [Fact]
    public async Task TheDocumentsTheBackfillWritesAreASubsetOfTheMirrorsListing_OverAWorldMixingEveryClass()
    {
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)));
        world.EmlArchive();
        world.Document(Attachment, EmailAttachmentSource, LinkedToC);
        world.Document(SavedAttachment, ("sprk_parentdocument", EmlRef));
        world.Document(HandLinked, LinkedToC);

        // A hand-linked document whose source type someone edited to an email value IS in the mirror's set and is written: still
        // inside the set (R2-S4: the source type only narrows).
        var edited = Guid.Parse("15415415-0000-4000-8000-000000000a04");
        world.Document(edited, LinkedToC, SourceType(EmailDocumentClassifier.SourceTypeEmailAttachment));

        // Not in the set at all: an email source type with no link to C; a document linked to another communication; a child of
        // an archive of another communication; a document with no link at all.
        var otherCommunication = new EntityReference("sprk_communication", Guid.NewGuid());
        var otherArchive = Guid.Parse("15415415-0000-4000-8000-000000000a05");
        var outsiders = new[]
        {
            Guid.Parse("15415415-0000-4000-8000-000000000a06"),
            Guid.Parse("15415415-0000-4000-8000-000000000a07"),
            Guid.Parse("15415415-0000-4000-8000-000000000a08"),
            Guid.Parse("15415415-0000-4000-8000-000000000a09"),
        };
        world.Document(otherArchive, ("sprk_relatedcommunication", otherCommunication), ("sprk_isemailarchive", true));
        world.Document(outsiders[0], EmailAttachmentSource);
        world.Document(outsiders[1], ("sprk_relatedcommunication", otherCommunication), EmailAttachmentSource);
        world.Document(outsiders[2], ("sprk_parentdocument", new EntityReference("sprk_document", otherArchive)), EmailAttachmentSource);
        world.Document(outsiders[3]);
        var outsiderVersions = outsiders.Append(otherArchive).ToDictionary(d => d, d => world.Directory.Version("sprk_document", d));

        var listing = ListedFor(world, EmailDocuments.Concat([HandLinked, edited]).Concat(outsiders).Append(otherArchive));
        var report = await world.NewMirror().BackfillAsync(CommunicationId, apply: false, CancellationToken.None);
        var applied = await world.NewMirror().BackfillAsync(CommunicationId, apply: true, CancellationToken.None);

        listing.Should().BeEquivalentTo([Eml, Attachment, SavedAttachment, HandLinked, edited], "the mirror's own set");
        foreach (var run in new[] { report, applied })
            run.Documents.Select(d => d.DocumentId).Should().BeSubsetOf(listing, "the backfill only ever decides the mirror's set");
        FactOf(applied, edited).Class.Should().Be(EmailDocumentClass.EmailAttachment);
        FactOf(applied, edited).Outcome.Should().Be(BackfillDocumentOutcome.Filled);
        FactOf(applied, HandLinked).Outcome.Should().Be(BackfillDocumentOutcome.LinkedOnly);
        applied.DocumentWrites().Should().BeEquivalentTo([Eml, Attachment, SavedAttachment, edited]);
        foreach (var (document, version) in outsiderVersions)
            ShouldBeUntouched(world, document, version);
        outsiders.Append(otherArchive).Should().OnlyContain(d => !applied.Documents.Any(f => f.DocumentId == d));
    }

    /// <summary>The ids among <paramref name="candidates"/> that the mirror's listing reads for C: linked to C, or saved under an
    /// archive of C (computed from the rows, independently of the production listing).</summary>
    private static IReadOnlyList<Guid> ListedFor(EmailFilingMirrorWorld world, IEnumerable<Guid> candidates)
    {
        var rows = candidates.Distinct().Select(world.Row).ToArray();
        var archives = rows
            .Where(r => r.GetAttributeValue<bool?>("sprk_isemailarchive") == true && Held(r, "sprk_relatedcommunication") == CommunicationId)
            .Select(r => r.Id).ToHashSet();
        return rows
            .Where(r => Held(r, "sprk_relatedcommunication") == CommunicationId
                        || (Held(r, "sprk_parentdocument") is { } parent && archives.Contains(parent)))
            .Select(r => r.Id).ToArray();
    }

    [Fact]
    public async Task TheBackfillAndTheMirrorGiveTheSameClassForTheSameRow()
    {
        // One world mixing every class, every document filed to C's prior record. The one classifier is what both read.
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        var noType = Guid.Parse("15415415-0000-4000-8000-000000000a0a");
        var unknownType = Guid.Parse("15415415-0000-4000-8000-000000000a0b");
        world.Document(noType, LinkedToC, ("sprk_matter", MatterRef(OldMatter)));
        world.Document(unknownType, LinkedToC, SourceType(659490099), ("sprk_matter", MatterRef(OldMatter)));
        var everyDocument = EmailDocuments.Concat([noType, unknownType]).ToArray();
        var expected = EmailDocumentClassifier.Classify(everyDocument.Select(world.Row).ToArray(), CommunicationId);

        var report = await world.NewMirror().BackfillAsync(CommunicationId, apply: false, CancellationToken.None);
        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        report.Documents.ToDictionary(d => d.DocumentId, d => d.Class).Should().BeEquivalentTo(expected);
        var mirrorSaysHandLinked = answer.EmailDocumentsHandLinked;
        var backfillSaysLinkedOnly = report.Documents.Where(d => d.Class == EmailDocumentClass.LinkedOnly).Select(d => d.DocumentId);
        mirrorSaysHandLinked.Should().BeEquivalentTo(backfillSaysLinkedOnly);
        mirrorSaysHandLinked.Should().BeEquivalentTo(expected.Where(c => c.Value == EmailDocumentClass.LinkedOnly).Select(c => c.Key));
        mirrorSaysHandLinked.Should().BeEquivalentTo([noType, unknownType]);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // i, held, failed: what the core's answers are counted as; nothing is retried
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ARowVersionConflict_IsSkippedAndCounted_AndNotRetried()
    {
        var world = EmptyFiledWorld();
        world.BeforeDocumentWrite = id =>
        {
            if (id == Attachment)
            {
                world.Directory.Write(
                    "sprk_document", id, new Dictionary<string, object?> { ["sprk_documentdescription"] = Guid.NewGuid().ToString() });
            }
        };

        var result = await world.NewMirror().BackfillAsync(CommunicationId, apply: true, CancellationToken.None);

        FactOf(result, Attachment).Outcome.Should().Be(BackfillDocumentOutcome.Conflict);
        result.Conflict.Should().Be(1);
        result.Filled.Should().Be(2, "the pass goes on with the others");
        Held(world.Row(Attachment), "sprk_matter").Should().BeNull("nothing was written to the document that changed");
        world.DocumentWrites.Count(w => w.Id == Attachment).Should().Be(1, "one attempt: a conflict is skipped, never retried");
    }

    [Fact]
    public async Task ACoreOutcomeTheCodeDoesNotRecognise_IsCountedAsAConflict_AndNotRetried()
    {
        var world = EmptyFiledWorld();
        var resolver = new DecoratedResolver(world.Resolver)
        {
            Answer = request => request.RecordId == Attachment
                ? RecordOwnerResolution.Refused(RecordOwnerRefusal.ParentUndetermined, "Test: a refusal that is no secure exit")
                : null,
        };

        var result = await MirrorWith(world, resolver).BackfillAsync(CommunicationId, apply: true, CancellationToken.None);

        FactOf(result, Attachment).Outcome.Should().Be(BackfillDocumentOutcome.Conflict);
        result.Filled.Should().Be(2);
        resolver.Asked.Count(id => id == Attachment).Should().Be(1, "not retried");
        Held(world.Row(Attachment), "sprk_matter").Should().BeNull();
    }

    [Fact]
    public async Task AFaultOnOneDocument_IsFailedForThatDocument_AndThePassContinues()
    {
        var world = EmptyFiledWorld();
        var resolver = new DecoratedResolver(world.Resolver)
        {
            Fault = request => request.RecordId == Eml ? new InvalidOperationException("Test: Dataverse fault") : null,
        };

        var result = await MirrorWith(world, resolver).BackfillAsync(CommunicationId, apply: true, CancellationToken.None);

        FactOf(result, Eml).Outcome.Should().Be(BackfillDocumentOutcome.Failed);
        result.Failed.Should().Be(1);
        result.Filled.Should().Be(2);
        Held(world.Row(Attachment), "sprk_matter").Should().Be(NewMatter);
        Held(world.Row(SavedAttachment), "sprk_matter").Should().Be(NewMatter);
    }

    [Fact]
    public async Task ADocumentWhoseMoveTheCoreRefusesForAMissingF3_IsHeld_AndNothingIsWritten()
    {
        // The attachment is held in the Secure Record business unit while filed to nothing: filing it to an ordinary matter would
        // take it out of isolation, which the core refuses with no person's F3 rights to ask (the backfill has no caller).
        var world = EmptyFiledWorld();
        world.Directory.WithRecord(
            "sprk_document", Attachment, OwnershipDirectory.SecureBu, owningTeam: OwnershipDirectory.SecureNamedTeam,
            extra: new Dictionary<string, object>
            {
                ["sprk_relatedcommunication"] = CommunicationRef,
                ["sprk_sourcetype"] = new OptionSetValue(EmailDocumentClassifier.SourceTypeEmailAttachment),
            });
        var version = world.Directory.Version("sprk_document", Attachment);

        var result = await world.NewMirror().BackfillAsync(CommunicationId, apply: true, CancellationToken.None);

        FactOf(result, Attachment).Outcome.Should().Be(BackfillDocumentOutcome.HeldSecureExit);
        result.HeldSecureExit.Should().Be(1);
        ShouldBeUntouched(world, Attachment, version);
        Held(world.Row(Attachment), "sprk_matter").Should().BeNull();
        result.Filled.Should().Be(2, "the others are filled");
    }

    private static EmailDocumentFilingMirror MirrorWith(EmailFilingMirrorWorld world, IRecordOwnershipResolver resolver) =>
        new(resolver, world.Restamper, world.Children, world.AppOnly.Object, world.MirrorLog, world.Indexing.Object);

    /// <summary>The real resolver with a seam to make the core's reparent answer something else, or fault, for one document.</summary>
    private sealed class DecoratedResolver(IRecordOwnershipResolver inner) : IRecordOwnershipResolver
    {
        public Func<RecordReparent, RecordOwnerResolution?>? Answer { get; init; }

        public Func<RecordReparent, Exception?>? Fault { get; init; }

        public List<Guid> Asked { get; } = new();

        public Task<Guid?> ResolveOwningTeamAsync(RecordOwnershipContext context, CancellationToken ct) =>
            inner.ResolveOwningTeamAsync(context, ct);

        public Task<RecordOwnerResolution> ResolveOwnerAsync(RecordOwnershipContext context, CancellationToken ct) =>
            inner.ResolveOwnerAsync(context, ct);

        public Task<RecordOwnerResolution> ReparentAsync(
            RecordReparent request, Func<CancellationToken, Task> applyChange, CancellationToken ct)
        {
            if (request.EntityLogicalName != "sprk_document")
                return inner.ReparentAsync(request, applyChange, ct);

            Asked.Add(request.RecordId);
            if (Fault?.Invoke(request) is { } fault)
                return Task.FromException<RecordOwnerResolution>(fault);

            return Answer?.Invoke(request) is { } answer ? Task.FromResult(answer) : inner.ReparentAsync(request, applyChange, ct);
        }
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Fast follow: the backfill writes what the mirror writes
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The one expectation: what every email document of <paramref name="communication"/> holds in each owned column
    /// (<c>TargetsOf</c> over <c>EmailDocumentFilingMap</c>), as a column → record id map.</summary>
    private static Dictionary<string, Guid?> ExpectedColumns(Entity communication) =>
        EmailDocumentFilingMirror.TargetsOf(communication)!.ToDictionary(t => t.Key, t => t.Value?.Id);

    private static Dictionary<string, Guid?> OwnedColumnsOf(EmailFilingMirrorWorld world, Guid document) =>
        EmailDocumentFilingMap.OwnedColumns.ToDictionary(c => c, c => Held(world.Row(document), c));

    [Fact]
    public async Task ForTheSameC_TheBackfillWritesTheColumnsTheMirrorWrites()
    {
        // The same filing of C — matter and project — reached two ways: a re-file of C moves its documents (the mirror); the
        // backfill fills documents that were filed to nothing.
        (string, object)[] filing = [("sprk_regardingmatter", MatterRef(NewMatter)), ("sprk_regardingproject", ProjectRef(Project))];

        var viaMirror = new EmailFilingMirrorWorld().StandardDocuments();
        var answer = await viaMirror.RefileAsync(RefileOf(
            viaMirror.Caller(ReadAndAppendTo), ("sprk_regardingmatter", MatterRef(NewMatter)), ("sprk_regardingproject", ProjectRef(Project))));
        answer.IsRefused.Should().BeFalse(answer.Reason);

        var viaBackfill = new EmailFilingMirrorWorld();
        viaBackfill.EmailCommunication(filing);
        viaBackfill.EmlArchive();
        viaBackfill.Document(Attachment, EmailAttachmentSource, LinkedToC);
        viaBackfill.Document(SavedAttachment, ("sprk_parentdocument", EmlRef));
        var result = await viaBackfill.NewMirror().BackfillAsync(CommunicationId, apply: true, CancellationToken.None);
        result.Filled.Should().Be(3);

        var expected = ExpectedColumns(viaBackfill.CommunicationRow);
        expected.Should().BeEquivalentTo(ExpectedColumns(viaMirror.CommunicationRow));
        expected["sprk_matter"].Should().Be(NewMatter);
        expected["sprk_relatedproject"].Should().Be(Project);
        foreach (var document in EmailDocuments)
        {
            OwnedColumnsOf(viaMirror, document).Should().BeEquivalentTo(expected, $"the mirror's write of {document}");
            OwnedColumnsOf(viaBackfill, document).Should().BeEquivalentTo(expected, $"the backfill's write of {document}");
        }
    }
}

internal static class BackfillResultExtensions
{
    /// <summary>The ids of the documents the run wrote (outcome <c>Filled</c> or <c>Reshaped</c>).</summary>
    public static IReadOnlyList<Guid> DocumentWrites(this EmailDocumentBackfillResult result) =>
        result.Documents
            .Where(d => d.Outcome is BackfillDocumentOutcome.Filled or BackfillDocumentOutcome.Reshaped)
            .Select(d => d.DocumentId)
            .ToArray();
}
