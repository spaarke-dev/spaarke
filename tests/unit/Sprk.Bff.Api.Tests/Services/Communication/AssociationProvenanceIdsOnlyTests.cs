using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models.Ai.RecordSearch;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Engine.Rungs;
using Sprk.Bff.Api.Services.Communication.Models;
using Xunit;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// Provenance stores ids, not display values; names are resolved for the reader at display time. These tests run
/// the REAL rungs (over mocked index / Dataverse boundaries, ADR-038), the REAL ladder mapper and the REAL
/// <c>sprk_associationprovenance</c> serializer, and assert that the stored JSON carries the candidates' ids and
/// entities but none of their names, record numbers or file names. They also cover
/// <see cref="SuggestionCandidateAccess.Scrub"/> for the attachment-document contributor.
/// </summary>
public class AssociationProvenanceIdsOnlyTests
{
    private const string MatterName = "Northwind Harbour Expansion";
    private const string MatterNumber = "MAT-482913";
    private const string ContactName = "Priya Raman";
    private const string DocumentFileName = "Northwind lease schedule.pdf";
    private const string DocumentName = "Harbour lease schedule (executed)";
    private const string SemanticRecordName = "Contoso Supply Arbitration";
    private const string SemanticReason = "Description match: Contoso arbitration over supply contract";

    [Fact]
    public async Task SerializedProvenance_ForNamedCandidates_ContainsIdsButNoDisplayValues()
    {
        var matterId = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        var docMatterId = Guid.NewGuid();
        var semanticId = Guid.NewGuid();

        var message = new NormalizedMessage
        {
            Direction = CommunicationDirection.Incoming,
            Subject = $"Re: {MatterName} - call with {ContactName}",
            BodyText = "Please see the attached schedule.",
            From = "sender@external.com",
            Attachments = new[] { new NormalizedAttachment { Name = DocumentFileName } },
        };

        // Record-name rung (name + number on the candidate record).
        var recordIndex = new Mock<IRecordMatchingAi>();
        recordIndex.Setup(m => m.SearchAsync(It.IsAny<RecordSearchRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(RungTestSupport.SearchResponse(new RecordSearchResult
            {
                RecordId = matterId.ToString(),
                RecordType = RecordEntityType.Matter,
                RecordName = MatterName,
                ReferenceNumbers = new[] { MatterNumber },
                ConfidenceScore = 0.7,
            }));
        var recordRung = new RecordNameMatchRung(
            RungTestSupport.ScopeFactoryFor(recordIndex.Object),
            Options.Create(new RecordNameMatchOptions()),
            NullLogger<RecordNameMatchRung>.Instance);

        // Contact-name rung.
        var dv = new Mock<ICommunicationDataverseService>();
        dv.Setup(d => d.QueryContactsByFullNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<DataverseEntity>());
        dv.Setup(d => d.QueryContactsByFullNameAsync(
                It.Is<string>(n => string.Equals(n, ContactName, StringComparison.OrdinalIgnoreCase)),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new DataverseEntity("contact") { Id = contactId, ["fullname"] = ContactName } });
        var contactRung = new ContactNameMatchRung(
            dv.Object, Options.Create(new ContactNameMatchOptions()), NullLogger<ContactNameMatchRung>.Instance);

        // Attachment-document rung (file name + document name on the matched document).
        var entities = new Mock<IGenericEntityService>();
        var document = new DataverseEntity("sprk_document", documentId)
        {
            ["sprk_filename"] = DocumentFileName,
            ["sprk_documentname"] = DocumentName,
            ["sprk_matter"] = new EntityReference("sprk_matter", docMatterId),
        };
        entities.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<DataverseEntity> { document }));
        var attachmentRung = new AttachmentDocumentAssociationRung(
            entities.Object, NullLogger<AttachmentDocumentAssociationRung>.Instance);

        // Semantic rung (index match reasons quote the candidate's name/description).
        var semanticIndex = new Mock<IRecordMatchingAi>();
        semanticIndex.Setup(m => m.SearchAsync(It.IsAny<RecordSearchRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(RungTestSupport.SearchResponse(
                RungTestSupport.Hit(RecordEntityType.Project, semanticId, 0.72, SemanticRecordName,
                    $"Name match: {SemanticRecordName}", SemanticReason)));
        var semanticRung = new SemanticMatchRung(
            RungTestSupport.ScopeFactoryFor(semanticIndex.Object),
            Options.Create(new SemanticMatchOptions()),
            NullLogger<SemanticMatchRung>.Instance);

        var matches = new List<RungMatch>();
        foreach (var rung in new IAssociationRung[] { recordRung, contactRung, attachmentRung, semanticRung })
            matches.AddRange(await rung.EvaluateAsync(message, new AssociationContext(), CancellationToken.None));

        // Each rung fired, so every display value had a chance to reach the trail.
        matches.Select(m => m.Rung).Should().Contain(new[]
        {
            RungKind.RecordNameMatch, RungKind.ContactNameMatch, RungKind.DocumentAssociation, RungKind.SemanticMatch,
        });

        var decision = AssociationTestSupport.Mapper().Decide(matches, CommunicationDirection.Incoming, null);
        var json = IncomingAssociationResolver.SerializeProvenance(decision.Provenance);

        // Must fire: no candidate display value anywhere in the stored JSON.
        foreach (var displayValue in new[]
                 {
                     MatterName, MatterNumber, ContactName, DocumentFileName, DocumentName, SemanticRecordName,
                     "Northwind", "Contoso", "Priya",
                 })
        {
            json.Should().NotContain(displayValue, $"provenance stores ids, not display values ('{displayValue}')");
        }

        // The stored text escapes quotes ("), so also check the decoded contributor/signal strings.
        var stored = System.Text.Json.JsonSerializer.Deserialize<AssociationProvenance>(
            json, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var provenanceStrings = stored.Candidates.SelectMany(c => c.Contributors).Select(c => c.Provenance)
            .Concat(stored.Signals.Select(s => s.Provenance))
            .ToList();
        provenanceStrings.Should().NotBeEmpty();
        foreach (var text in provenanceStrings)
        {
            text.Should().NotContain("name=\"");
            text.Should().NotContain("number=\"");
            foreach (var displayValue in new[] { MatterName, MatterNumber, ContactName, DocumentFileName, DocumentName, SemanticRecordName })
                text.Should().NotContain(displayValue);
        }

        // Must not fire: the ids, entities, rungs and engine reasons are still there.
        decision.Provenance.Version.Should().Be(AssociationProvenance.CurrentVersion);
        json.Should().Contain("\"version\":2");
        foreach (var id in new[] { matterId, contactId, docMatterId, semanticId })
            json.Should().Contain(id.ToString("D"));
        json.Should().Contain(documentId.ToString("D"));
        json.Should().Contain("record-name-match:sprk_matter:where=subject:matched=name");
        json.Should().Contain("contact-name-match:where=subject:matched=fullname");
        json.Should().Contain("attachment-document:document=");
        json.Should().Contain("link=sprk_matter:target=sprk_matter");
        json.Should().Contain("semantic:sprk_project:score=0.72:hybrid record-index match");
        json.Should().Contain("name in subject");
    }

    [Fact]
    public async Task Scrub_RemovesAttachmentDocumentContributorWhoseTargetWasRemoved()
    {
        var keptMatterId = Guid.NewGuid();
        var removedMatterId = Guid.NewGuid();

        // The attachment-document contributor as the real rung writes it, for the target the caller cannot read.
        var attachmentProvenance = await AttachmentContributorProvenanceFor(removedMatterId);

        var response = ResponseWith(
            Candidate(keptMatterId,
                Contributor("RecordNameMatch", "record-name-match:sprk_matter:where=subject:matched=name:reason=\"name in subject\""),
                Contributor("DocumentAssociation", attachmentProvenance)),
            Candidate(removedMatterId, Contributor("DocumentAssociation", attachmentProvenance)));

        var scrubbed = SuggestionCandidateAccess.Scrub(response, new HashSet<Guid> { removedMatterId });

        var kept = scrubbed.Candidates.Should().ContainSingle().Subject;
        kept.TargetId.Should().Be(keptMatterId.ToString("D"));
        kept.Contributors.Should().ContainSingle()
            .Which.Provenance.Should().StartWith("record-name-match:");
        System.Text.Json.JsonSerializer.Serialize(scrubbed).Should().NotContain(removedMatterId.ToString("D"));
    }

    [Fact]
    public async Task Scrub_KeepsAttachmentDocumentContributorWhoseTargetIsReadable()
    {
        var keptMatterId = Guid.NewGuid();
        var removedOtherId = Guid.NewGuid();
        var attachmentProvenance = await AttachmentContributorProvenanceFor(keptMatterId);

        var response = ResponseWith(Candidate(keptMatterId, Contributor("DocumentAssociation", attachmentProvenance)));

        var scrubbed = SuggestionCandidateAccess.Scrub(response, new HashSet<Guid> { removedOtherId });

        var kept = scrubbed.Candidates.Should().ContainSingle().Subject;
        kept.TargetId.Should().Be(keptMatterId.ToString("D"));
        kept.Contributors.Should().ContainSingle().Which.Provenance.Should().Be(attachmentProvenance);
        attachmentProvenance.Should().Contain("link=sprk_matter:target=sprk_matter");
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private static async Task<string> AttachmentContributorProvenanceFor(Guid targetMatterId)
    {
        var entities = new Mock<IGenericEntityService>();
        var document = new DataverseEntity("sprk_document", Guid.NewGuid())
        {
            ["sprk_filename"] = DocumentFileName,
            ["sprk_matter"] = new EntityReference("sprk_matter", targetMatterId),
        };
        entities.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<DataverseEntity> { document }));
        var rung = new AttachmentDocumentAssociationRung(entities.Object, NullLogger<AttachmentDocumentAssociationRung>.Instance);

        var matches = await rung.EvaluateAsync(
            new NormalizedMessage
            {
                Direction = CommunicationDirection.Incoming,
                Subject = "Documents enclosed",
                Attachments = new[] { new NormalizedAttachment { Name = DocumentFileName } },
            },
            new AssociationContext(),
            CancellationToken.None);

        return matches.Should().ContainSingle().Subject.Provenance;
    }

    private static SuggestedContributor Contributor(string rung, string provenance) =>
        new() { Rung = rung, Confidence = 0.65, Provenance = provenance };

    private static SuggestedCandidate Candidate(Guid targetId, params SuggestedContributor[] contributors) =>
        new()
        {
            Field = "sprk_regardingmatter",
            TargetEntity = "sprk_matter",
            TargetId = targetId.ToString("D"),
            ReinforcedConfidence = 0.65,
            DeterministicConfidence = 0.65,
            Written = false,
            Conflict = false,
            Contributors = contributors,
        };

    private static SuggestAssociationsResponse ResponseWith(params SuggestedCandidate[] candidates) =>
        new()
        {
            CommunicationId = Guid.NewGuid(),
            Status = "Suggested",
            AutoFileEligible = false,
            Candidates = candidates,
        };
}
