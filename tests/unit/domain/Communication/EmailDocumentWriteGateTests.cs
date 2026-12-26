using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// spaarkeai-word-add-in-r1 task 156 (part 156a): <see cref="EmailDocumentWriteGate"/> decides, for a pending write on one
/// document, Unchanged / RefuseIdentityLink / OwnRefile / DelegateToCommunication / Refuse. The movable set is the mirror's
/// (classifier Archive, ArchiveChild or EmailAttachment; C an email; no invoice submission in C's listing); the inverse map is
/// notes §3, row by row. Doubles: the app-only entity service only (an in-memory row store, strict).
/// </summary>
public class EmailDocumentWriteGateTests
{
    private static readonly Guid C = Guid.Parse("15615615-0000-4000-8000-000000000001");
    private static readonly Guid OtherC = Guid.Parse("15615615-0000-4000-8000-000000000002");
    private static readonly Guid Eml = Guid.Parse("15615615-0000-4000-8000-000000000011");
    private static readonly Guid Attachment = Guid.Parse("15615615-0000-4000-8000-000000000012");
    private static readonly Guid SavedAttachment = Guid.Parse("15615615-0000-4000-8000-000000000013");
    private static readonly Guid HandLinked = Guid.Parse("15615615-0000-4000-8000-000000000014");
    private static readonly Guid Standalone = Guid.Parse("15615615-0000-4000-8000-000000000015");
    private static readonly Guid Matter = Guid.Parse("15615615-0000-4000-8000-000000000021");
    private static readonly Guid OtherMatter = Guid.Parse("15615615-0000-4000-8000-000000000022");
    private static readonly Guid Project = Guid.Parse("15615615-0000-4000-8000-000000000023");
    private static readonly Guid Target = Guid.Parse("15615615-0000-4000-8000-000000000031");

    private readonly Mock<IGenericEntityService> _appOnly = new(MockBehavior.Strict);
    private readonly Dictionary<(string Table, Guid Id), Entity> _rows = new();
    private bool _listingTooLarge;
    private readonly HashSet<Guid> _faulting = new();
    private readonly HashSet<Guid> _answeredNull = new();

    public EmailDocumentWriteGateTests()
    {
        _appOnly
            .Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) =>
            {
                if (_faulting.Contains(id))
                    throw new InvalidOperationException("Test: Dataverse faulted.");
                if (_answeredNull.Contains(id))
                    return Task.FromResult<Entity>(null!);
                var row = _rows[(table, id)];
                var copy = new Entity(table, id);
                foreach (var column in columns.Where(row.Contains))
                    copy[column] = row[column];
                return Task.FromResult(copy);
            });
        _appOnly
            .Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) => Task.FromResult(Answer(query)));

        // The standard world: an email communication C filed to Matter (Resolved); its .eml, an attachment linked to C, one saved
        // under the .eml, each on the direct matter lookup; a document hand-linked to C (no email source type).
        Communication(C, CommunicationType.Email, AssociationStatusCodes.Resolved);
        _rows[("sprk_communication", C)]["sprk_regardingmatter"] = Ref("sprk_matter", Matter);
        Document(Eml, ("sprk_relatedcommunication", Ref("sprk_communication", C)), ("sprk_isemailarchive", true),
            ("sprk_matter", Ref("sprk_matter", Matter)));
        Document(Attachment, ("sprk_relatedcommunication", Ref("sprk_communication", C)), EmailAttachmentSource,
            ("sprk_matter", Ref("sprk_matter", Matter)));
        Document(SavedAttachment, ("sprk_parentdocument", Ref("sprk_document", Eml)), ("sprk_matter", Ref("sprk_matter", Matter)));
        Document(HandLinked, ("sprk_relatedcommunication", Ref("sprk_communication", C)), ("sprk_matter", Ref("sprk_matter", Matter)));
    }

    private EmailDocumentWriteGate Gate => new(_appOnly.Object, NullLogger<EmailDocumentWriteGate>.Instance);

    private Task<EmailDocumentWriteGateResult> DecideAsync(Guid document, params (string Column, EntityReference? Target)[] changes) =>
        Gate.DecideAsync(document, changes.ToDictionary(c => c.Column, c => c.Target), CancellationToken.None);

    // ── §3 inverse map, row by row ───────────────────────────────────────────────────────────────

    public static TheoryData<string, string, string> InverseMap => new()
    {
        { "sprk_matter", "sprk_matter", "sprk_regardingmatter" },
        { "sprk_relatedmatter", "sprk_matter", "sprk_regardingmatter" },
        { "sprk_project", "sprk_project", "sprk_regardingproject" },
        { "sprk_relatedproject", "sprk_project", "sprk_regardingproject" },
        { "sprk_invoice", "sprk_invoice", "sprk_regardinginvoice" },
        { "sprk_relatedinvoice", "sprk_invoice", "sprk_regardinginvoice" },
        { "sprk_workassignment", "sprk_workassignment", "sprk_regardingworkassignment" },
        { "sprk_relatedworkassignment", "sprk_workassignment", "sprk_regardingworkassignment" },
        { "sprk_relatedservicerequest", "sprk_servicerequest", "sprk_regardingservicerequest" },
        { "sprk_relatedevent", "sprk_event", "sprk_regardingevent" },
        { "sprk_relatedorganization", "sprk_organization", "sprk_regardingorganization" },
        { "sprk_relatedcontact", "contact", "sprk_regardingperson" },
    };

    [Theory]
    [MemberData(nameof(InverseMap))]
    public async Task InverseMap_OneRecordNamed_DelegatesMovingCToThatRecord(string documentColumn, string table, string communicationColumn)
    {
        EmailDocumentWriteGate.CommunicationColumnFor(documentColumn).Should().Be(communicationColumn);

        var result = await DecideAsync(Attachment, (documentColumn, Ref(table, Target)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.DelegateToCommunication);
        result.CommunicationId.Should().Be(C);
        result.DocumentClass.Should().Be(EmailDocumentClass.EmailAttachment);
        result.Move!.Unfiles.Should().BeFalse();
        result.Move.Target!.LogicalName.Should().Be(table);
        result.Move.Target.Id.Should().Be(Target);
        result.Move.CommunicationColumn.Should().Be(communicationColumn);
        // Re-filing means moving: C's other regarding columns are cleared.
        result.Move.CommunicationChanges.Should().HaveCount(RegardingFieldMap.All.Count);
        result.Move.CommunicationChanges.Where(c => c.Value is not null).Should().ContainSingle()
            .Which.Key.Should().Be(communicationColumn);
    }

    [Fact]
    public void InverseMap_CoversEveryOwnedColumnAndNothingElse()
    {
        var rows = InverseMap.Select(r => (string)r[0]).ToArray();
        rows.Should().BeEquivalentTo(EmailDocumentFilingMap.OwnedColumns);
        EmailDocumentWriteGate.CommunicationColumnFor("sprk_relatedagreement").Should().BeNull();
        EmailDocumentWriteGate.CommunicationColumnFor("sprk_relatedcommunication").Should().BeNull();
    }

    [Fact]
    public void TriggerColumns_AreTheIdentityLinksTheOwnedColumnsAndTheNonMappableOnes()
    {
        EmailDocumentWriteGate.IdentityLinkColumns.Should().BeEquivalentTo(
            "sprk_relatedcommunication", "sprk_parentdocument", "sprk_email", "sprk_isemailarchive");
        EmailDocumentWriteGate.NonMappableColumns.Should().BeEquivalentTo(
            "sprk_relatedagreement", "sprk_relatedtodo", "sprk_relatedvendororg", "sprk_canonicaldocument",
            // IP module (ACCEPTED, uac-r2 2026-12-17): the IP links have no communication column, so a generic update that sets one
            // on an email document is refused as NonMappable, like the agreement and to-do links.
            "sprk_relatedipfamily", "sprk_relatedipright");
        EmailDocumentWriteGate.TriggerColumns.Should().BeEquivalentTo(
            EmailDocumentWriteGate.IdentityLinkColumns
                .Concat(EmailDocumentFilingMap.OwnedColumns)
                .Concat(EmailDocumentWriteGate.NonMappableColumns)
                .Append("sprk_sourcetype")
                .Append("sprk_emailmessageid"));
    }

    // ── Task 156 review: the source type reclassifies a document ────────────────────────────────────────────

    private const int UserUpload = 659490000;
    private const int EmailArchiveType = 659490003;
    private const int EmailAttachmentType = 659490004;

    private Task<EmailDocumentWriteGateResult> DecideSourceTypeAsync(Guid document, EmailDocumentSourceTypeWrite sourceType) =>
        Gate.DecideAsync(document, new Dictionary<string, EntityReference?> { ["sprk_sourcetype"] = null }, CancellationToken.None,
            sourceType);

    private static void SourceTypeRefused(EmailDocumentWriteGateResult result, EmailDocumentWriteRefusal refusal)
    {
        result.Decision.Should().Be(EmailDocumentWriteDecision.RefuseIdentityLink);
        result.Refusal.Should().Be(refusal);
        result.Column.Should().Be("sprk_sourcetype");
    }

    [Theory]
    [InlineData("eml", UserUpload)]
    [InlineData("attachment", UserUpload)]
    [InlineData("attachment", null)]
    [InlineData("saved", EmailAttachmentType)]
    public async Task SourceType_AnyChangeOnAnEmailDocument_IsRefused(string which, int? value)
    {
        // Must fire: before the review fix sprk_sourcetype was no trigger column, so the write was Unchanged; the attachment then
        // classed LinkedOnly and its next re-file was its own, away from its communication.
        var document = which switch { "eml" => Eml, "attachment" => Attachment, _ => SavedAttachment };

        SourceTypeRefused(await DecideSourceTypeAsync(document, new EmailDocumentSourceTypeWrite(value)),
            EmailDocumentWriteRefusal.SourceTypeChange);
    }

    [Theory]
    [InlineData("hand-linked", EmailAttachmentType)]
    [InlineData("hand-linked", EmailArchiveType)]
    [InlineData("standalone", EmailAttachmentType)]
    public async Task SourceType_AnEmailTypeOnAnOrdinaryDocument_IsRefused(string which, int value)
    {
        // Must fire: a hand-linked document given the Email Attachment type would move with its communication from then on.
        Document(Standalone, ("sprk_matter", Ref("sprk_matter", Matter)));

        SourceTypeRefused(await DecideSourceTypeAsync(which == "hand-linked" ? HandLinked : Standalone,
            new EmailDocumentSourceTypeWrite(new OptionSetValue(value))), EmailDocumentWriteRefusal.SourceTypeChange);
    }

    [Theory]
    [InlineData("hand-linked")]
    [InlineData("standalone")]
    public async Task SourceType_ANonEmailTypeOnAnOrdinaryDocument_GoesOn(string which)
    {
        Document(Standalone, ("sprk_matter", Ref("sprk_matter", Matter)));

        var result = await DecideSourceTypeAsync(which == "hand-linked" ? HandLinked : Standalone,
            new EmailDocumentSourceTypeWrite(UserUpload));

        result.Decision.Should().Be(EmailDocumentWriteDecision.OwnRefile);
        result.Move.Should().BeNull();
    }

    [Theory]
    [InlineData("not-given")]
    [InlineData("unreadable")]
    [InlineData("fault")]
    public async Task SourceType_AValueNotGivenOrUnreadable_OrAReadFault_IsRefused_FailingClosed(string which)
    {
        Document(Standalone, ("sprk_matter", Ref("sprk_matter", Matter)));
        if (which == "fault")
            _faulting.Add(Standalone);

        var result = await DecideSourceTypeAsync(Standalone, which switch
        {
            "not-given" => default,
            "unreadable" => new EmailDocumentSourceTypeWrite("email attachment"),
            _ => new EmailDocumentSourceTypeWrite(UserUpload),
        });

        SourceTypeRefused(result, EmailDocumentWriteRefusal.SourceTypeUnclassified);
    }

    [Fact]
    public void TryReadSourceType_ReadsEveryShapeAWriterHolds()
    {
        foreach (var value in new object?[]
                 {
                     EmailAttachmentType, (long)EmailAttachmentType, new OptionSetValue(EmailAttachmentType), "659490004",
                     System.Text.Json.JsonSerializer.SerializeToElement(EmailAttachmentType),
                     System.Text.Json.JsonSerializer.SerializeToElement("659490004"),
                 })
        {
            EmailDocumentWriteGate.TryReadSourceType(value, out var read).Should().BeTrue(value?.ToString());
            read.Should().Be(EmailAttachmentType);
        }

        EmailDocumentWriteGate.TryReadSourceType(null, out var cleared).Should().BeTrue();
        cleared.Should().BeNull();
        EmailDocumentWriteGate.TryReadSourceType(new { }, out _).Should().BeFalse();
    }

    // ── Task 156 review: one value per column ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("eml")]
    [InlineData("ordinary")]
    public async Task ADuplicateColumn_APlainKeyBesideItsBind_IsRefused_WithNothingRead(string which)
    {
        // Must fire: before the review fix the gate decided on one of the two values (a move to Target here) while the write
        // could send the other (a clear).
        _appOnly.Invocations.Clear();

        var result = await DecideAsync(which == "eml" ? Eml : Standalone,
            ("sprk_matter", null), ("sprk_Matter@odata.bind", Ref("sprk_matter", Target)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.Refuse);
        result.Refusal.Should().Be(EmailDocumentWriteRefusal.DuplicateColumn);
        result.Column.Should().Be("sprk_matter");
        _appOnly.Invocations.Should().BeEmpty("a duplicate is refused before anything is read");
    }

    [Fact]
    public void TryAddChange_KeysByTheNormalizedColumn_AndRefusesASecondSpelling()
    {
        var changes = new Dictionary<string, EntityReference?>(StringComparer.OrdinalIgnoreCase);

        EmailDocumentWriteGate.TryAddChange(changes, "sprk_Matter@odata.bind", Ref("sprk_matter", Target)).Should().BeTrue();
        EmailDocumentWriteGate.TryAddChange(changes, "sprk_matter", null).Should().BeFalse();

        changes.Should().ContainSingle().Which.Key.Should().Be("sprk_matter");
        changes["sprk_matter"]!.Id.Should().Be(Target, "the refused second spelling changed nothing");
    }

    [Theory]
    [InlineData("eml")]
    [InlineData("attachment")]
    [InlineData("saved")]
    public async Task MovableSet_ArchiveArchiveChildAndEmailAttachment_AllDelegate(string which)
    {
        var (document, expected) = which switch
        {
            "eml" => (Eml, EmailDocumentClass.Archive),
            "attachment" => (Attachment, EmailDocumentClass.EmailAttachment),
            _ => (SavedAttachment, EmailDocumentClass.ArchiveChild),
        };

        var result = await DecideAsync(document, ("sprk_matter", Ref("sprk_matter", OtherMatter)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.DelegateToCommunication);
        result.CommunicationId.Should().Be(C);
        result.DocumentClass.Should().Be(expected);
        result.CommunicationConfirmed.Should().BeTrue();
        result.Move!.Target!.Id.Should().Be(OtherMatter);
    }

    [Fact]
    public async Task RelatedOnlyColumn_TriggersDetection()
    {
        // A write of only a related column skips the writer's reparent; the gate still sees a re-file.
        var result = await DecideAsync(Attachment, ("sprk_relatedorganization", Ref("sprk_organization", Target)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.DelegateToCommunication);
        result.Move!.CommunicationColumn.Should().Be("sprk_regardingorganization");
    }

    [Fact]
    public async Task ColumnSpellings_AreNormalized()
    {
        var result = await DecideAsync(Attachment, ("sprk_Matter@odata.bind", Ref("sprk_matter", OtherMatter)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.DelegateToCommunication);
        result.Move!.CommunicationColumn.Should().Be("sprk_regardingmatter");
    }

    [Fact]
    public async Task SameRecordInDirectAndRelatedColumns_IsOneRecord()
    {
        var result = await DecideAsync(Attachment,
            ("sprk_matter", Ref("sprk_matter", OtherMatter)), ("sprk_relatedmatter", Ref("sprk_matter", OtherMatter)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.DelegateToCommunication);
        result.Move!.Target!.Id.Should().Be(OtherMatter);
    }

    [Fact]
    public async Task UnconfirmedC_StillDelegates_AndSaysSo()
    {
        Communication(C, CommunicationType.Email, AssociationStatusCodes.Suggested);
        _rows[("sprk_communication", C)]["sprk_regardingmatter"] = Ref("sprk_matter", Matter); // B4: the attachment follows C

        var result = await DecideAsync(Attachment, ("sprk_matter", Ref("sprk_matter", OtherMatter)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.DelegateToCommunication);
        result.CommunicationConfirmed.Should().BeFalse();
    }

    // ── Unfile / refusals ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task EveryFilingLookupCleared_DelegatesUnfilingC()
    {
        Document(Attachment, ("sprk_relatedcommunication", Ref("sprk_communication", C)), EmailAttachmentSource,
            ("sprk_matter", Ref("sprk_matter", Matter)), ("sprk_relatedproject", Ref("sprk_project", Project)));
        _rows[("sprk_communication", C)]["sprk_regardingproject"] = Ref("sprk_project", Project); // B4: it follows C

        var result = await DecideAsync(Attachment, ("sprk_matter", null), ("sprk_relatedproject", new EntityReference("sprk_project", Guid.Empty)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.DelegateToCommunication);
        result.Move!.Unfiles.Should().BeTrue();
        result.Move.Target.Should().BeNull();
        result.Move.CommunicationChanges.Values.Should().OnlyContain(v => v == null);
    }

    [Fact]
    public async Task PartialClear_IsRefused()
    {
        Document(Attachment, ("sprk_relatedcommunication", Ref("sprk_communication", C)), EmailAttachmentSource,
            ("sprk_matter", Ref("sprk_matter", Matter)), ("sprk_relatedproject", Ref("sprk_project", Project)));
        _rows[("sprk_communication", C)]["sprk_regardingproject"] = Ref("sprk_project", Project); // B4: it follows C

        var result = await DecideAsync(Attachment, ("sprk_relatedproject", null));

        result.Decision.Should().Be(EmailDocumentWriteDecision.Refuse);
        result.Refusal.Should().Be(EmailDocumentWriteRefusal.PartialClear);
        result.Move.Should().BeNull();
    }

    [Fact]
    public async Task SeveralRecords_AreRefused()
    {
        var result = await DecideAsync(Attachment,
            ("sprk_matter", Ref("sprk_matter", OtherMatter)), ("sprk_relatedproject", Ref("sprk_project", Project)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.Refuse);
        result.Refusal.Should().Be(EmailDocumentWriteRefusal.SeveralRecords);
        result.Move.Should().BeNull();
    }

    [Theory]
    [InlineData("sprk_relatedagreement", "sprk_agreement")]
    [InlineData("sprk_relatedtodo", "sprk_todo")]
    [InlineData("sprk_relatedvendororg", "sprk_organization")]
    [InlineData("sprk_canonicaldocument", "sprk_document")]
    // IP module (ACCEPTED, uac-r2 2026-12-17): a generic update that sets an IP link on an email document is refused.
    [InlineData("sprk_relatedipfamily", "sprk_ipfamily")]
    [InlineData("sprk_relatedipright", "sprk_ipright")]
    public async Task NonMappableColumn_IsRefused(string column, string table)
    {
        var result = await DecideAsync(Attachment, (column, Ref(table, Target)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.Refuse);
        result.Refusal.Should().Be(EmailDocumentWriteRefusal.NonMappable);
        result.Column.Should().Be(column);
    }

    [Fact]
    public async Task LookupNamingAnotherTable_IsRefusedAsNonMappable()
    {
        var result = await DecideAsync(Attachment, ("sprk_matter", Ref("sprk_project", Project)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.Refuse);
        result.Refusal.Should().Be(EmailDocumentWriteRefusal.NonMappable);
        result.Column.Should().Be("sprk_matter");
    }

    public static TheoryData<string, string> IdentityLinksOnEveryKindOfDocument()
    {
        var data = new TheoryData<string, string>();
        foreach (var column in new[] { "sprk_relatedcommunication", "sprk_email", "sprk_isemailarchive", "sprk_emailmessageid" })
        {
            data.Add(column, "email");
            data.Add(column, "non-email");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(IdentityLinksOnEveryKindOfDocument))]
    public async Task IdentityLink_IsRefusedOnEveryDocument_BeforeAnythingIsRead(string column, string kind)
    {
        var document = kind == "email" ? Attachment : Standalone;
        Document(Standalone, ("sprk_matter", Ref("sprk_matter", Matter)));
        _appOnly.Invocations.Clear();

        var result = await DecideAsync(document,
            ("sprk_matter", Ref("sprk_matter", OtherMatter)),
            (column, column is "sprk_isemailarchive" or "sprk_emailmessageid" ? null : Ref("sprk_document", Target)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.RefuseIdentityLink);
        result.Column.Should().Be(column);
        _appOnly.Invocations.Should().BeEmpty("an identity link is refused on every document, with nothing read");
    }

    [Fact]
    public async Task IdentityLink_ClearedInBindSpelling_IsRefused()
    {
        var result = await DecideAsync(SavedAttachment, ("sprk_ParentDocument@odata.bind", null));

        result.Decision.Should().Be(EmailDocumentWriteDecision.RefuseIdentityLink);
        result.Column.Should().Be("sprk_parentdocument");
    }

    // ── Uac-r2 review B4 (2026-12-15): delegated only when the document follows C as stored ───────────────────

    [Theory]
    [InlineData("eml")]
    [InlineData("attachment")]
    [InlineData("saved-attachment")]
    public async Task B4_AnEmailDocumentFiledOnItsOwn_KeepsItsOwnRefile_AndNeverMovesC(string which)
    {
        var document = which switch { "eml" => Eml, "attachment" => Attachment, _ => SavedAttachment };
        _rows[("sprk_document", document)]["sprk_matter"] = Ref("sprk_matter", OtherMatter); // filed apart from C (Matter)

        var result = await DecideAsync(document, ("sprk_matter", Ref("sprk_matter", Target)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.OwnRefile, "a document filed on its own never moves C (must fire)");
        result.Move.Should().BeNull();
    }

    [Fact]
    public async Task B4_AnEmailDocumentStillOnAValidMarkersEarlierFiling_FollowsC_AndDelegates()
    {
        // C moved to Project; its marker's prior holds Matter, where the attachment still is: it follows C (must not fire).
        var c = _rows[("sprk_communication", C)];
        c["sprk_regardingmatter"] = null;
        c["sprk_regardingproject"] = Ref("sprk_project", Project);
        c[EmailDocumentFilingMirror.PendingMarkerColumn] = EmailDocumentFilingPendingMarker
            .Serialize(DateTime.UtcNow, [Ref("sprk_matter", Matter)], [Attachment]).Value;

        var result = await DecideAsync(Attachment, ("sprk_matter", Ref("sprk_matter", Target)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.DelegateToCommunication);
    }

    [Fact]
    public async Task B4_AnEmailDocumentOnTheFilingOfC_Delegates()
    {
        var result = await DecideAsync(Attachment, ("sprk_matter", Ref("sprk_matter", Target)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.DelegateToCommunication, "must not fire");
    }

    [Fact]
    public void AlwaysRefusedColumns_AreEveryIdentityLinkButTheParentDocument_AndTheArchivesMessageKey()
    {
        EmailDocumentWriteGate.AlwaysRefusedColumns.Should().BeEquivalentTo(
            "sprk_relatedcommunication", "sprk_email", "sprk_isemailarchive", "sprk_emailmessageid");
    }

    [Fact]
    public async Task A1_TheArchivesMessageKey_AloneOnAnOrdinaryDocument_IsRefused_BeforeAnythingIsRead()
    {
        // Uac-r2 review (2026-12-15): the capture-side link keys on sprk_emailmessageid, so a generic writer setting it on any
        // document chooses which communication that document is linked to.
        _appOnly.Invocations.Clear();

        var result = await DecideAsync(Standalone, ("sprk_EmailMessageId", null));

        result.Decision.Should().Be(EmailDocumentWriteDecision.RefuseIdentityLink);
        result.Column.Should().Be("sprk_emailmessageid");
        _appOnly.Invocations.Should().BeEmpty();
    }

    // ── The narrowed parent-document rule (uac-r2, 2026-12-15) ──────────────────────────────────

    private static readonly Guid OrdinaryParent = Guid.Parse("15615615-0000-4000-8000-000000000041");

    private void OrdinaryDocuments()
    {
        Document(Standalone, ("sprk_matter", Ref("sprk_matter", Matter)));
        Document(OrdinaryParent, ("sprk_matter", Ref("sprk_matter", Matter)));
    }

    private static void ShouldBeParentRefused(EmailDocumentWriteGateResult result, EmailDocumentWriteRefusal refusal)
    {
        result.Decision.Should().Be(EmailDocumentWriteDecision.RefuseIdentityLink);
        result.Column.Should().Be("sprk_parentdocument");
        result.Refusal.Should().Be(refusal);
    }

    [Fact]
    public async Task ParentRule_OrdinaryDocumentToAnOrdinaryParent_KeepsItsOwnPath()
    {
        OrdinaryDocuments();

        var result = await DecideAsync(Standalone, ("sprk_parentdocument", Ref("sprk_document", OrdinaryParent)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.OwnRefile);
    }

    [Theory]
    [InlineData("hand-linked")]
    [InlineData("attachment")]
    public async Task ParentRule_OrdinaryDocumentToANonArchiveDocumentOfC_KeepsItsOwnPath(string which)
    {
        // Must not fire: a hand-linked document of C, or an email attachment, is no archive and no archive child.
        OrdinaryDocuments();

        var result = await DecideAsync(Standalone, ("sprk_parentdocument", Ref("sprk_document", which == "attachment" ? Attachment : HandLinked)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.OwnRefile);
    }

    [Fact]
    public async Task ParentRule_OrdinaryDocumentToAnEmailArchive_IsRefused()
    {
        OrdinaryDocuments();

        var result = await DecideAsync(Standalone, ("sprk_parentdocument", Ref("sprk_document", Eml)));

        ShouldBeParentRefused(result, EmailDocumentWriteRefusal.EmailDocumentParent);
    }

    [Fact]
    public async Task ParentRule_OrdinaryDocumentToAnArchiveChild_IsRefused()
    {
        OrdinaryDocuments();

        var result = await DecideAsync(Standalone, ("sprk_parentdocument", Ref("sprk_document", SavedAttachment)));

        ShouldBeParentRefused(result, EmailDocumentWriteRefusal.EmailDocumentParent);
    }

    [Fact]
    public async Task ParentRule_AnArchiveWithNoCommunication_StillCountsAsAnArchive()
    {
        // Fails toward "email document": the stored shape decides, no communication need match.
        OrdinaryDocuments();
        Document(Target, ("sprk_isemailarchive", true));

        var result = await DecideAsync(Standalone, ("sprk_parentdocument", Ref("sprk_document", Target)));

        ShouldBeParentRefused(result, EmailDocumentWriteRefusal.EmailDocumentParent);
    }

    [Theory]
    [InlineData("eml", "Archive")]
    [InlineData("attachment", "EmailAttachment")]
    [InlineData("saved", "ArchiveChild")]
    public async Task ParentRule_AnEmailDocumentToAnyParent_IsRefused(string which, string documentClass)
    {
        OrdinaryDocuments();
        var document = which switch { "eml" => Eml, "attachment" => Attachment, _ => SavedAttachment };

        var result = await DecideAsync(document, ("sprk_parentdocument", Ref("sprk_document", OrdinaryParent)));

        ShouldBeParentRefused(result, EmailDocumentWriteRefusal.EmailDocumentParent);
        result.DocumentClass.Should().Be(Enum.Parse<EmailDocumentClass>(documentClass));
    }

    [Fact]
    public async Task ParentRule_AnArchiveChildMovedAwayFromItsArchive_IsRefused()
    {
        OrdinaryDocuments();

        var moved = await DecideAsync(SavedAttachment, ("sprk_parentdocument", Ref("sprk_document", OrdinaryParent)));
        var cleared = await DecideAsync(SavedAttachment, ("sprk_parentdocument", null));

        ShouldBeParentRefused(moved, EmailDocumentWriteRefusal.EmailDocumentParent);
        ShouldBeParentRefused(cleared, EmailDocumentWriteRefusal.EmailDocumentParent);
    }

    [Theory]
    [InlineData("document-faults")]
    [InlineData("document-null")]
    [InlineData("document-missing")]
    [InlineData("stored-parent-faults")]
    [InlineData("new-parent-faults")]
    [InlineData("new-parent-null")]
    [InlineData("new-parent-missing")]
    [InlineData("new-parents-parent-faults")]
    [InlineData("new-parent-not-a-document")]
    public async Task ParentRule_AReadThatCannotClassify_Refuses_NeverFallsThrough(string fault)
    {
        OrdinaryDocuments();
        var document = Standalone;
        var parent = Ref("sprk_document", OrdinaryParent);
        switch (fault)
        {
            case "document-faults": _faulting.Add(Standalone); break;
            case "document-null": _answeredNull.Add(Standalone); break;
            case "document-missing": _rows.Remove(("sprk_document", Standalone)); break;
            case "stored-parent-faults":
                Document(Standalone, ("sprk_parentdocument", Ref("sprk_document", HandLinked)));
                _faulting.Add(HandLinked);
                break;
            case "new-parent-faults": _faulting.Add(OrdinaryParent); break;
            case "new-parent-null": _answeredNull.Add(OrdinaryParent); break;
            case "new-parent-missing": parent = Ref("sprk_document", Target); break;
            case "new-parents-parent-faults":
                Document(OrdinaryParent, ("sprk_parentdocument", Ref("sprk_document", HandLinked)));
                _faulting.Add(HandLinked);
                break;
            case "new-parent-not-a-document": parent = Ref("sprk_matter", Matter); break;
        }

        var result = await DecideAsync(document, ("sprk_parentdocument", parent));

        ShouldBeParentRefused(result, EmailDocumentWriteRefusal.ParentUnclassified);
    }

    // ── Own re-file (not in the mirror's movable set) ────────────────────────────────────────────

    [Fact]
    public async Task LinkedOnlyDocument_KeepsItsOwnRefile()
    {
        var result = await DecideAsync(HandLinked, ("sprk_matter", Ref("sprk_matter", OtherMatter)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.OwnRefile);
        result.DocumentClass.Should().Be(EmailDocumentClass.LinkedOnly);
        result.Move.Should().BeNull();
    }

    [Fact]
    public async Task InvoiceSubmission_AnyDocumentOfC_KeepsItsOwnRefile()
    {
        // The marker is on ANOTHER document of C: "invoice submission" is decided over C's whole listing.
        _rows[("sprk_document", Eml)]["sprk_restrictedbysubmission"] = true;

        var result = await DecideAsync(Attachment, ("sprk_matter", Ref("sprk_matter", OtherMatter)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.OwnRefile);
        result.CommunicationId.Should().Be(C);
        result.Move.Should().BeNull();
    }

    [Fact]
    public async Task ChatCommunication_KeepsItsOwnRefile()
    {
        Communication(C, CommunicationType.TeamsMessage, AssociationStatusCodes.Resolved);

        var result = await DecideAsync(Attachment, ("sprk_matter", Ref("sprk_matter", OtherMatter)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.OwnRefile);
        result.Move.Should().BeNull();
    }

    [Fact]
    public async Task StandaloneAttachmentWithNoCommunication_KeepsItsOwnRefile()
    {
        // Q9: an email-attachment source type, but linked to no communication and saved under no .eml.
        Document(Standalone, EmailAttachmentSource, ("sprk_matter", Ref("sprk_matter", Matter)));

        var result = await DecideAsync(Standalone, ("sprk_matter", Ref("sprk_matter", OtherMatter)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.OwnRefile);
        result.CommunicationId.Should().BeNull();
    }

    [Fact]
    public async Task DocumentUnderANonArchiveParent_KeepsItsOwnRefile()
    {
        Document(Standalone, ("sprk_parentdocument", Ref("sprk_document", HandLinked)));

        var result = await DecideAsync(Standalone, ("sprk_matter", Ref("sprk_matter", OtherMatter)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.OwnRefile);
        result.CommunicationId.Should().BeNull();
    }

    // ── Unchanged / fail closed ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task NonLinkEdit_IsUnchanged_AndReadsNothing()
    {
        var result = await Gate.DecideAsync(
            Attachment,
            new Dictionary<string, EntityReference?> { ["sprk_documentname"] = null, ["sprk_documentdescription"] = null },
            CancellationToken.None);

        result.Decision.Should().Be(EmailDocumentWriteDecision.Unchanged);
        _appOnly.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task DocumentOfTwoCommunications_IsRefused()
    {
        Communication(OtherC, CommunicationType.Email, AssociationStatusCodes.Resolved);
        Document(SavedAttachment, ("sprk_parentdocument", Ref("sprk_document", Eml)),
            ("sprk_relatedcommunication", Ref("sprk_communication", OtherC)), EmailAttachmentSource);

        var result = await DecideAsync(SavedAttachment, ("sprk_matter", Ref("sprk_matter", OtherMatter)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.Refuse);
        result.Refusal.Should().Be(EmailDocumentWriteRefusal.CommunicationAmbiguous);
    }

    [Fact]
    public async Task ListingTooLargeToClassify_IsRefused()
    {
        _listingTooLarge = true;

        var result = await DecideAsync(Attachment, ("sprk_matter", Ref("sprk_matter", OtherMatter)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.Refuse);
        result.Refusal.Should().Be(EmailDocumentWriteRefusal.ListingTooLarge);
    }

    // ── #3880: a Message's attachments follow it as an email's do ─────────────────────────────────

    private const int MessageAttachmentType = 659490007;

    private static readonly Guid MessageAttachment = Guid.Parse("15615615-0000-4000-8000-000000000016");

    /// <summary>C is a Message filed to Matter (Resolved), with one Message Attachment linked to it on the same matter.</summary>
    private void MessageWorld()
    {
        Communication(C, CommunicationType.Message, AssociationStatusCodes.Resolved);
        _rows[("sprk_communication", C)]["sprk_regardingmatter"] = Ref("sprk_matter", Matter);
        Document(MessageAttachment, ("sprk_relatedcommunication", Ref("sprk_communication", C)),
            ("sprk_sourcetype", new OptionSetValue(MessageAttachmentType)), ("sprk_matter", Ref("sprk_matter", Matter)));
    }

    [Fact]
    public void Message3880_TheSourceTypeValue_IsTheClassifiers()
    {
        EmailDocumentClassifier.SourceTypeMessageAttachment.Should().Be(MessageAttachmentType);
    }

    [Fact]
    public async Task Message3880_AMessageAttachmentsReFile_DelegatesMovingTheMessage()
    {
        MessageWorld();

        var result = await DecideAsync(MessageAttachment, ("sprk_matter", Ref("sprk_matter", OtherMatter)));

        result.Decision.Should().Be(EmailDocumentWriteDecision.DelegateToCommunication);
        result.CommunicationId.Should().Be(C);
        result.DocumentClass.Should().Be(EmailDocumentClass.EmailAttachment);
        result.Move!.Target!.Id.Should().Be(OtherMatter);
    }

    [Theory]
    [InlineData(UserUpload)]
    [InlineData(EmailAttachmentType)]
    [InlineData(null)]
    public async Task Message3880_AnyChangeOfAMessageAttachmentsSourceType_IsRefused(int? value)
    {
        // Must fire: before the #3880 integration EmailClassOf did not know the Message Attachment type, so the change went on (a
        // clear or a non-email value) and the attachment would class LinkedOnly from then on, re-filed apart from its Message.
        MessageWorld();

        SourceTypeRefused(await DecideSourceTypeAsync(MessageAttachment, new EmailDocumentSourceTypeWrite(value)),
            EmailDocumentWriteRefusal.SourceTypeChange);
    }

    [Theory]
    [InlineData("hand-linked")]
    [InlineData("standalone")]
    public async Task Message3880_TheMessageAttachmentTypeOnAnOrdinaryDocument_IsRefused(string which)
    {
        // Must fire: a hand-linked document given the Message Attachment type would move with its communication from then on.
        Document(Standalone, ("sprk_matter", Ref("sprk_matter", Matter)));

        SourceTypeRefused(await DecideSourceTypeAsync(which == "hand-linked" ? HandLinked : Standalone,
            new EmailDocumentSourceTypeWrite(new OptionSetValue(MessageAttachmentType))), EmailDocumentWriteRefusal.SourceTypeChange);
    }

    [Fact]
    public async Task Message3880_AMessageAttachmentsParentDocument_IsRefused()
    {
        // Must fire: the narrowed parent-document rule refuses an email document's parent change; a Message Attachment is one.
        MessageWorld();

        var result = await DecideAsync(MessageAttachment, ("sprk_parentdocument", Ref("sprk_document", HandLinked)));

        ShouldBeParentRefused(result, EmailDocumentWriteRefusal.EmailDocumentParent);
        result.DocumentClass.Should().Be(EmailDocumentClass.EmailAttachment);
    }

    // ── The in-memory app-only store ─────────────────────────────────────────────────────────────

    private static (string Column, object Value) EmailAttachmentSource =>
        ("sprk_sourcetype", new OptionSetValue(EmailDocumentClassifier.SourceTypeEmailAttachment));

    private static EntityReference Ref(string table, Guid id) => new(table, id);

    private void Communication(Guid id, CommunicationType type, int status)
    {
        var row = new Entity("sprk_communication", id)
        {
            ["sprk_communicationtype"] = new OptionSetValue((int)type),
            ["sprk_associationstatus"] = new OptionSetValue(status),
        };
        _rows[("sprk_communication", id)] = row;
    }

    private void Document(Guid id, params (string Column, object Value)[] columns)
    {
        var row = new Entity("sprk_document", id);
        foreach (var (column, value) in columns)
            row[column] = value;
        _rows[("sprk_document", id)] = row;
    }

    private EntityCollection Answer(QueryExpression query)
    {
        var condition = query.Criteria.Conditions.Single();
        var matches = _rows.Values
            .Where(r => r.LogicalName == query.EntityName)
            .Where(r => r.GetAttributeValue<EntityReference>(condition.AttributeName) is { } link
                        && condition.Values.Select(v => (Guid)v).Contains(link.Id))
            .Select(Copy)
            .ToList();
        return new EntityCollection(matches) { MoreRecords = _listingTooLarge };
    }

    private static Entity Copy(Entity row)
    {
        var copy = new Entity(row.LogicalName, row.Id);
        foreach (var attribute in row.Attributes)
            copy[attribute.Key] = attribute.Value;
        return copy;
    }
}
