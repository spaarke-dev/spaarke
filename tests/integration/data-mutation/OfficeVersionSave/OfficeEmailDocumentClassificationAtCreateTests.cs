// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/OfficeVersionSave/**`
//   - Justification: spaarkeai-word-add-in-r1 task 155g — the Office save's create (OfficeDocumentPersistence) classifies an email
//     document IN the create (an Email save's .eml is an archive, a standalone attachment is an Email Attachment, never both; the
//     submission .eml keeps its archive flag and never takes the attachment source type), the follow-up update no longer writes the
//     archive flag (one writer), and the email-filing guard admits an Attachment save while still refusing a Document save and the
//     submission narrowing. The persistence is built bare (the internal test constructor, ADR-038 A2), as
//     OfficeDocumentPersistenceWithoutCommunicationSeamsTests builds it.

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Documents;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

[Trait("status", "task-155g-word-add-in-r1")]
public sealed class OfficeEmailDocumentClassificationAtCreateTests
{
    private const string RfcId = "<CAF0-155g@mail.example.com>";
    private static readonly Guid CommunicationId = Guid.Parse("155a0000-0000-4000-8000-0000000000c1");

    // ── (a) the classification is in the CREATE, and only there ──────────────────────────────────────────────────────

    [Fact]
    public async Task AnEmailSave_TheEmlIsAnArchiveInTheCreate_NeverAnAttachment_AndTheUpdateNoLongerWritesTheFlag()
    {
        var (persistence, created, updates) = Bare();

        await persistence.CreateDocumentWithSpePointersAsync(
            EmailSave(), "drive1", "item1", null, "Status.eml", "Status", 100, "user-oid", CancellationToken.None,
            owningTeamId: RecordOwnershipResolverDouble.DefaultTeamId, emailCommunicationId: CommunicationId,
            emailCommunicationResolved: true);

        created().IsEmailArchive.Should().BeTrue("the .eml is its communication's archive from its first write");
        created().SourceType.Should().BeNull();
        updates.Should().ContainSingle().Which.IsEmailArchive.Should().BeNull("one writer: the create");
    }

    [Fact]
    public async Task AStandaloneAttachmentSave_IsAnEmailAttachmentInTheCreate_NeverAnArchive()
    {
        var (persistence, created, updates) = Bare();

        await persistence.CreateDocumentWithSpePointersAsync(
            AttachmentSave(), "drive1", "item1", null, "Terms.pdf", "Terms.pdf", 100, "user-oid", CancellationToken.None,
            owningTeamId: RecordOwnershipResolverDouble.DefaultTeamId, emailCommunicationId: CommunicationId,
            emailCommunicationResolved: true);

        created().SourceType.Should().Be(EmailDocumentClassifier.SourceTypeEmailAttachment);
        created().IsEmailArchive.Should().BeNull();
        updates.Should().ContainSingle().Which.SourceType.Should().BeNull("the follow-up update carries no classification");
    }

    [Fact]
    public async Task ADocumentSave_CarriesNoClassification()
    {
        var (persistence, created, _) = Bare();

        await persistence.CreateDocumentWithSpePointersAsync(
            new SaveRequest { ContentType = SaveContentType.Document, Document = new DocumentMetadata { FileName = "a.docx" } },
            "drive1", "item1", null, "a.docx", "a.docx", 100, "user-oid", CancellationToken.None,
            owningTeamId: RecordOwnershipResolverDouble.DefaultTeamId);

        created().SourceType.Should().BeNull();
        created().IsEmailArchive.Should().BeNull();
    }

    // ── (d) the submission .eml: its archive flag at create, never the attachment source type ────────────────────────

    [Fact]
    public async Task TheSubmissionEml_IsAnArchiveInTheCreate_AndNeverTakesTheAttachmentSourceType()
    {
        var (persistence, created, _) = Bare();

        await persistence.CreateDocumentWithSpePointersAsync(
            EmailSave(), "drive1", "item1", null, "Invoice.eml", "Invoice", 100, "user-oid", CancellationToken.None,
            owningTeamId: RecordOwnershipResolverDouble.DefaultTeamId, emailCommunicationId: CommunicationId,
            emailCommunicationResolved: true, submissionNarrowing: true);

        created().RestrictedBySubmission.Should().BeTrue("the submission's own narrowing, unchanged");
        created().IsEmailArchive.Should().BeTrue();
        created().SourceType.Should().BeNull();
    }

    // ── 7. the email-filing guard ─────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheGuard_AdmitsAnEmailFilingForAStandaloneAttachmentUnderItsCommunication()
    {
        var (persistence, created, _) = Bare();

        await persistence.CreateDocumentWithSpePointersAsync(
            AttachmentSave(), "drive1", "item1", null, "Terms.pdf", "Terms.pdf", 100, "user-oid", CancellationToken.None,
            owningTeamId: RecordOwnershipResolverDouble.DefaultTeamId, emailCommunicationId: CommunicationId,
            emailCommunicationResolved: true, emailFilingAtCreate: Filing());

        created().RelatedCommunicationId.Should().Be(CommunicationId);
    }

    [Fact]
    public async Task TheGuard_StillRefusesAnEmailFilingForADocumentSave_BeforeAnyWrite()
    {
        var (persistence, created, _) = Bare();

        var act = () => persistence.CreateDocumentWithSpePointersAsync(
            new SaveRequest { ContentType = SaveContentType.Document, Document = new DocumentMetadata { FileName = "a.docx" } },
            "drive1", "item1", null, "a.docx", "a.docx", 100, "user-oid", CancellationToken.None,
            owningTeamId: RecordOwnershipResolverDouble.DefaultTeamId, emailCommunicationId: CommunicationId,
            emailFilingAtCreate: Filing());

        await act.Should().ThrowAsync<InvalidOperationException>();
        created.Invoking(c => c()).Should().Throw<InvalidOperationException>("no document was created");
    }

    [Fact]
    public async Task TheGuard_StillRefusesAnEmailFilingWithTheSubmissionNarrowing_BeforeAnyWrite()
    {
        var (persistence, created, _) = Bare();

        var act = () => persistence.CreateDocumentWithSpePointersAsync(
            EmailSave(), "drive1", "item1", null, "Invoice.eml", "Invoice", 100, "user-oid", CancellationToken.None,
            owningTeamId: RecordOwnershipResolverDouble.DefaultTeamId, emailCommunicationId: CommunicationId,
            submissionNarrowing: true, emailFilingAtCreate: Filing());

        await act.Should().ThrowAsync<InvalidOperationException>();
        created.Invoking(c => c()).Should().Throw<InvalidOperationException>("no document was created");
    }

    [Fact]
    public async Task TheGuard_StillRefusesAnEmailFilingForAnAttachmentWithNoCommunication_BeforeAnyWrite()
    {
        var (persistence, created, _) = Bare();

        var act = () => persistence.CreateDocumentWithSpePointersAsync(
            AttachmentSave(), "drive1", "item1", null, "Terms.pdf", "Terms.pdf", 100, "user-oid", CancellationToken.None,
            owningTeamId: RecordOwnershipResolverDouble.DefaultTeamId, emailFilingAtCreate: Filing());

        await act.Should().ThrowAsync<InvalidOperationException>();
        created.Invoking(c => c()).Should().Throw<InvalidOperationException>("no document was created");
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────────

    private static EmailFilingAtCreate Filing() => new(
        new Dictionary<string, EntityReference?>(),
        new EmailDocumentFilingMirror.CreateFiling.AccessDecision(true, null, null, null));

    private static SaveRequest EmailSave() => new()
    {
        ContentType = SaveContentType.Email,
        Email = new EmailMetadata { Subject = "Status", SenderEmail = "counsel@test.com", InternetMessageId = RfcId },
    };

    private static SaveRequest AttachmentSave() => new()
    {
        ContentType = SaveContentType.Attachment,
        Attachment = new AttachmentMetadata { AttachmentId = "att-155g", FileName = "Terms.pdf", ParentEmailId = RfcId },
    };

    private static (OfficeDocumentPersistence Persistence, Func<CreateDocumentRequest> Created, List<UpdateDocumentRequest> Updates) Bare()
    {
        CreateDocumentRequest? created = null;
        var updates = new List<UpdateDocumentRequest>();
        var documents = new Mock<IDocumentDataverseService>();
        documents.Setup(d => d.CreateDocumentAsync(It.IsAny<CreateDocumentRequest>(), It.IsAny<CancellationToken>()))
            .Callback<CreateDocumentRequest, CancellationToken>((r, _) => created = r)
            .ReturnsAsync(Guid.NewGuid().ToString());
        documents.Setup(d => d.UpdateDocumentAsync(It.IsAny<string>(), It.IsAny<UpdateDocumentRequest>(), It.IsAny<CancellationToken>()))
            .Callback<string, UpdateDocumentRequest, CancellationToken>((_, u, _) => updates.Add(u))
            .Returns(Task.CompletedTask);

        var dedup = new Mock<ContentDedupDetector>(MockBehavior.Loose, null!, null!, null!, NullLogger<ContentDedupDetector>.Instance);
        dedup.Setup(d => d.ReconcileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DedupDecision("h", IsDuplicate: false, CanonicalDocumentId: null));
        dedup.Setup(d => d.ResolveContentIdentityAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(((string?)null, (Guid?)null));

        var persistence = new OfficeDocumentPersistence(
            documents.Object, dedup.Object, NullLogger<OfficeDocumentPersistence>.Instance);

        return (persistence, () => created ?? throw new InvalidOperationException("no sprk_document was created"), updates);
    }
}
