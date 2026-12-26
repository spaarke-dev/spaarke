using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Engine.Rungs;
using Sprk.Bff.Api.Services.Communication.Models;
using Xunit;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// Rung 3.7 (attachment→document association, 061 UAT / F1) tests. The rung matches an incoming attachment to
/// an existing <c>sprk_document</c> (via the mocked <see cref="IGenericEntityService"/> boundary) and surfaces
/// that document's OWN matter/project/invoice links as SUGGESTED association candidates — never auto-file
/// (RungKind.DocumentAssociation is not in the mapper's auto-file-eligible set). Closes the UAT gap where an
/// attached file already filed to a matter contributed nothing to the email's association.
/// </summary>
public class AttachmentDocumentAssociationRungTests
{
    private readonly Mock<IGenericEntityService> _svc = new();

    private AttachmentDocumentAssociationRung Rung() =>
        new(_svc.Object, NullLogger<AttachmentDocumentAssociationRung>.Instance);

    private void SetupDocuments(params DataverseEntity[] docs) =>
        _svc.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(docs.ToList()));

    private static DataverseEntity Document(Guid id, string fileName, params (string field, string entity, Guid id)[] links)
    {
        var e = new DataverseEntity("sprk_document", id) { ["sprk_filename"] = fileName };
        foreach (var (field, entity, linkId) in links)
            e[field] = new EntityReference(entity, linkId);
        return e;
    }

    private static NormalizedMessage MessageWithAttachment(string fileName) => new()
    {
        Direction = CommunicationDirection.Incoming,
        Subject = "FYI - documents enclosed",
        Attachments = new[] { new NormalizedAttachment { Name = fileName } },
    };

    // ── 1. attachment filename matches a document filed to a matter → Suggested-band candidate ──

    [Fact]
    public async Task Evaluate_AttachmentMatchesDocumentFiledToMatter_SurfacesMatterAsSuggestedNeverAutoFile()
    {
        var matterId = Guid.NewGuid();
        SetupDocuments(Document(Guid.NewGuid(), "PAT 109270W-1 - Letter to Office.pdf",
            ("sprk_matter", "sprk_matter", matterId)));

        var matches = await Rung().EvaluateAsync(
            MessageWithAttachment("PAT 109270W-1 - Letter to Office.pdf"), new AssociationContext(), CancellationToken.None);

        var match = matches.Should().ContainSingle().Subject;
        match.RegardingFieldName.Should().Be("sprk_regardingmatter");
        match.Target!.Id.Should().Be(matterId);
        match.Rung.Should().Be(RungKind.DocumentAssociation);
        match.Confidence.Should().Be(0.65);
        match.Confidence.Should().BeLessThan(0.85, "a document's matter is INDIRECT evidence — surface for review, never auto-file");
        match.Provenance.Should().Contain("attachment-document");
    }

    [Fact]
    public async Task Evaluate_AsksForTheAttachmentNameInTheStoredNameAndInTheDocumentName()
    {
        // A file whose name was taken is stored under another name; its document keeps the user's (GitHub #4623).
        QueryExpression? asked = null;
        _svc.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Callback((QueryExpression q, CancellationToken _) => asked = q)
            .ReturnsAsync(new EntityCollection());

        await Rung().EvaluateAsync(MessageWithAttachment("Engagement letter.pdf"), new AssociationContext(), CancellationToken.None);

        var names = asked!.Criteria.Filters.Should().ContainSingle().Subject;
        names.FilterOperator.Should().Be(LogicalOperator.Or);
        names.Conditions.Where(c => c.Values.Contains("Engagement letter.pdf")).Select(c => c.AttributeName)
            .Should().BeEquivalentTo("sprk_filename", "sprk_documentname");
    }

    [Fact]
    public async Task Evaluate_ProvenanceStoresIdsNotDisplayValues_DocumentIdLinkTargetAndTargetId()
    {
        // Provenance stores ids, not display values: the document id, link field, target entity and target id —
        // never the document's file name or document name. Names are resolved for the reader at display time.
        var matterId = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        var doc = Document(documentId, "Engagement Letter Smith v Smith.pdf", ("sprk_matter", "sprk_matter", matterId));
        doc["sprk_documentname"] = "Smith engagement letter (signed)";
        SetupDocuments(doc);

        var matches = await Rung().EvaluateAsync(
            MessageWithAttachment("Engagement Letter Smith v Smith.pdf"), new AssociationContext(), CancellationToken.None);

        var match = matches.Should().ContainSingle().Subject;
        match.Target!.Id.Should().Be(matterId);
        match.Provenance.Should().Be(
            $"attachment-document:document={documentId:D}:link=sprk_matter:target=sprk_matter:targetid={matterId:D}");
        match.Provenance.Should().NotContain("name=\"");
        match.Provenance.Should().NotContain("Engagement Letter");
        match.Provenance.Should().NotContain("signed");
    }

    [Fact]
    public async Task Evaluate_DocumentMatch_MapperSuggestsButDoesNotAutoFileNorWrite()
    {
        // End-to-end through the real mapper: a lone document-association match must (a) NOT auto-file (its kind
        // is excluded from the auto-file-eligible set) and (b) NOT be WRITTEN as a filed association — it is a
        // surface-only SUGGESTION the reviewer confirms (061 UAT round-2). It is still surfaced as a candidate.
        var matterId = Guid.NewGuid();
        SetupDocuments(Document(Guid.NewGuid(), "Engagement Letter Smith v Smith.pdf",
            ("sprk_matter", "sprk_matter", matterId)));

        var matches = await Rung().EvaluateAsync(
            MessageWithAttachment("Engagement Letter Smith v Smith.pdf"), new AssociationContext(), CancellationToken.None);

        var decision = AssociationTestSupport.Mapper().Decide(matches, CommunicationDirection.Incoming, null);
        decision.AutoFiled.Should().BeFalse("a document-association match can never auto-file");
        decision.Status.Should().Be(AssociationStatusCodes.Suggested);
        decision.RegardingWrites.Should().BeEmpty("F1 matches are surface-only candidates — never written as a filed association");
        decision.Provenance.Candidates.Should().Contain(c => c.TargetId == matterId.ToString("D"),
            "the document's matter is still surfaced as a review candidate");
    }

    // ── 2. related-matter link maps to the regarding-matter field ──

    [Fact]
    public async Task Evaluate_DocumentRelatedMatterLink_MapsToRegardingMatter()
    {
        var matterId = Guid.NewGuid();
        SetupDocuments(Document(Guid.NewGuid(), "Invoice-10044725 backup.pdf",
            ("sprk_relatedmatter", "sprk_matter", matterId)));

        var matches = await Rung().EvaluateAsync(
            MessageWithAttachment("Invoice-10044725 backup.pdf"), new AssociationContext(), CancellationToken.None);

        matches.Should().ContainSingle().Which.RegardingFieldName.Should().Be("sprk_regardingmatter");
        matches[0].Target!.Id.Should().Be(matterId);
    }

    // ── 2b. type-agnostic: F1 follows EVERY record link the document carries (not hard-coded to a type) ──

    [Fact]
    public async Task Evaluate_TypeAgnostic_SurfacesEveryRecordLinkTheDocumentCarries()
    {
        // 061 UAT round-2 (owner: don't hard-code F1 to a single record type). F1 follows all links; relevance
        // is decided by the smart layer (suggest-band confidence + surface-only-not-written in the mapper +
        // reviewer), NOT by hard-coding types out. An attached invoice's invoice IS surfaced — as a dismissible
        // SUGGESTION (the mapper leaves it unwritten; see AssociationStatusMapper surface-only tests).
        var matterId = Guid.NewGuid();
        var invoiceId = Guid.NewGuid();
        SetupDocuments(Document(Guid.NewGuid(), "Invoice-10044725.pdf",
            ("sprk_matter", "sprk_matter", matterId),
            ("sprk_invoice", "sprk_invoice", invoiceId)));

        var matches = await Rung().EvaluateAsync(
            MessageWithAttachment("Invoice-10044725.pdf"), new AssociationContext(), CancellationToken.None);

        matches.Should().HaveCount(2);
        matches.Should().Contain(m => m.RegardingFieldName == "sprk_regardingmatter" && m.Target!.Id == matterId);
        matches.Should().Contain(m => m.RegardingFieldName == "sprk_regardinginvoice" && m.Target!.Id == invoiceId);
        matches.Should().OnlyContain(m => m.Rung == RungKind.DocumentAssociation && m.Confidence == 0.65);
    }

    // ── 3. cost gate: no attachments ⇒ no Dataverse query ──

    [Fact]
    public async Task Evaluate_NoAttachments_DoesNotQuery()
    {
        var message = new NormalizedMessage { Direction = CommunicationDirection.Incoming, Subject = "Hello", BodyText = "no attachments here" };

        var matches = await Rung().EvaluateAsync(message, new AssociationContext(), CancellationToken.None);

        matches.Should().BeEmpty();
        _svc.Verify(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()), Times.Never,
            "NFR-08: no attachment filenames or keywords ⇒ zero document queries");
    }

    [Fact]
    public async Task Evaluate_ShortGenericFileName_IsSkipped()
    {
        // "a.pdf" is below MinFileNameLength (8) — too weak a key; with no keywords either, no query runs.
        var message = new NormalizedMessage
        {
            Direction = CommunicationDirection.Incoming,
            Subject = "hi",
            Attachments = new[] { new NormalizedAttachment { Name = "a.pdf" } },
        };

        var matches = await Rung().EvaluateAsync(message, new AssociationContext(), CancellationToken.None);

        matches.Should().BeEmpty();
        _svc.Verify(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── 4. dedup: two documents pointing at the SAME matter → one candidate ──

    [Fact]
    public async Task Evaluate_TwoDocumentsSameMatter_EmitsSingleDedupedCandidate()
    {
        var matterId = Guid.NewGuid();
        SetupDocuments(
            Document(Guid.NewGuid(), "AQ_SEC FORM D.pdf", ("sprk_matter", "sprk_matter", matterId)),
            Document(Guid.NewGuid(), "PAT 109270W-1 - Letter.pdf", ("sprk_relatedmatter", "sprk_matter", matterId)));

        var message = new NormalizedMessage
        {
            Direction = CommunicationDirection.Incoming,
            Subject = "docs",
            Attachments = new[]
            {
                new NormalizedAttachment { Name = "AQ_SEC FORM D.pdf" },
                new NormalizedAttachment { Name = "PAT 109270W-1 - Letter.pdf" },
            },
        };

        var matches = await Rung().EvaluateAsync(message, new AssociationContext(), CancellationToken.None);

        matches.Should().ContainSingle("the same matter reached via two documents dedups to one candidate")
            .Which.Target!.Id.Should().Be(matterId);
    }

    // ── 5. NFR-04: a document-query failure degrades to no-match ──

    [Fact]
    public async Task Evaluate_QueryThrows_DegradesToEmpty_NoPropagation()
    {
        _svc.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("dataverse unavailable"));

        var act = async () => await Rung().EvaluateAsync(
            MessageWithAttachment("Engagement Letter Smith v Smith.pdf"), new AssociationContext(), CancellationToken.None);

        var matches = await act.Should().NotThrowAsync();
        matches.Which.Should().BeEmpty();
    }

    // ── 6. the 2026-09-05 hoist — the two columns invisible to BOTH pre-hoist copies now work ──

    [Fact]
    public async Task Evaluate_DocumentLinkedViaRelatedInvoiceOrRelatedWorkAssignment_SurfacesBothAsSuggestedCandidates()
    {
        // sprk_relatedinvoice / sprk_relatedworkassignment were missing from BOTH the Rung's old
        // 6-entry list AND ComposeService's — a document linked ONLY through one of these was
        // invisible to every consumer before the Spaarke.Dataverse.DocumentLinkFields hoist.
        var invoiceId = Guid.NewGuid();
        var workAssignmentId = Guid.NewGuid();
        SetupDocuments(Document(Guid.NewGuid(), "Combined Invoice and WA Packet.pdf",
            ("sprk_relatedinvoice", "sprk_invoice", invoiceId),
            ("sprk_relatedworkassignment", "sprk_workassignment", workAssignmentId)));

        var matches = await Rung().EvaluateAsync(
            MessageWithAttachment("Combined Invoice and WA Packet.pdf"), new AssociationContext(), CancellationToken.None);

        matches.Should().HaveCount(2);
        matches.Should().Contain(m => m.RegardingFieldName == "sprk_regardinginvoice" && m.Target!.Id == invoiceId);
        matches.Should().Contain(m => m.RegardingFieldName == "sprk_regardingworkassignment" && m.Target!.Id == workAssignmentId);
    }

    // spaarke-ip-module-r1 task 030, uac-r2 C1 (pin, unchanged behaviour): the IP links joined the vocabulary, but
    // RegardingFieldMap has no IP entry, so a document filed under an IP family or right suggests neither; its matter is
    // still suggested. Whether an IP record is ever suggested is task 032's regarding wiring.
    [Fact]
    public async Task Evaluate_DocumentAlsoLinkedToAnIpFamilyAndRight_SuggestsOnlyItsMatter()
    {
        var matterId = Guid.NewGuid();
        SetupDocuments(Document(Guid.NewGuid(), "Patent Assignment 2026.pdf",
            ("sprk_relatedmatter", "sprk_matter", matterId),
            ("sprk_relatedipfamily", "sprk_ipfamily", Guid.NewGuid()),
            ("sprk_relatedipright", "sprk_ipright", Guid.NewGuid())));

        var matches = await Rung().EvaluateAsync(
            MessageWithAttachment("Patent Assignment 2026.pdf"), new AssociationContext(), CancellationToken.None);

        matches.Should().ContainSingle().Which.Target!.Id.Should().Be(matterId);
        matches.Should().NotContain(m => m.Target!.LogicalName == "sprk_ipfamily" || m.Target!.LogicalName == "sprk_ipright");
    }

    [Fact]
    public async Task Evaluate_DocumentLinkedThroughEveryVocabularyColumn_SurfacesAMatchForEveryMappedTarget()
    {
        // Proves BuildMatches iterates the FULL shared Spaarke.Dataverse.DocumentLinkFields vocabulary
        // (16 columns) rather than the stale 6-entry list this rung carried before the 2026-09-05
        // hoist. Restricted to the columns whose target entity has a RegardingFieldMap entry today
        // (13 of 16 — sprk_agreement/sprk_communication/sprk_todo are deliberately excluded; see the
        // scope note on DocumentLinkFields and the coverage-gap this rung soft-skips by design).
        var mappableLinks = DocumentLinkFields.All
            .Where(f => !string.IsNullOrWhiteSpace(RegardingFieldMap.FieldFor(f.TargetEntityLogicalName)))
            .Select(f => (field: f.LogicalName, entity: f.TargetEntityLogicalName, id: Guid.NewGuid()))
            .ToArray();

        SetupDocuments(Document(Guid.NewGuid(), "Omnibus Filing Package 2026.pdf", mappableLinks));

        var matches = await Rung().EvaluateAsync(
            MessageWithAttachment("Omnibus Filing Package 2026.pdf"), new AssociationContext(), CancellationToken.None);

        matches.Should().HaveCount(mappableLinks.Length,
            "every vocabulary column whose target has a RegardingFieldMap entry must surface its own candidate");
        foreach (var (field, entity, id) in mappableLinks)
        {
            var expectedRegardingField = RegardingFieldMap.FieldFor(entity);
            matches.Should().Contain(m => m.RegardingFieldName == expectedRegardingField && m.Target!.Id == id,
                $"the link via '{field}' must surface as a candidate for {entity}");
        }
    }
}
