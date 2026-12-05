// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 154 (acceptance criteria "End to end with 160" and "Secondary records", uac-r2
//     marker condition 3) — what an EXTERNAL contact of the record an email was filed to sees of the email's documents after the
//     communication is re-filed: finished, and while the re-file is unfinished (the retry marker is set, the documents still on
//     the old record).
//
// Two worlds meet here. The REAL resolver and mirror run over EmailFilingMirrorWorld and settle the documents' filing and the
// communication's stored Access Permission; that state is then read by the REAL external routes (ExternalMultiRootRule,
// ExternalDocumentNarrowing, CommunicationOpenThreadGate) over the in-memory Web API of ExternalRootEventReadTests.FakeDataverse,
// the way task 160's tests drive them. Only Dataverse is a double (ADR-038 §4).

using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Api.ExternalAccess.Dtos;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Membership;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Tests.Api.ExternalAccess;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

[Trait("category", "external-access")]
public sealed class EmailDocumentFilingMirrorExternalPlaneTests : IClassFixture<ExternalMultiRootDocumentRouteTests.Fixture>
{
    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;

    private static readonly (string World, string Web)[] LinkColumns =
    [
        ("sprk_project", "_sprk_project_value"),
        ("sprk_matter", "_sprk_matter_value"),
        ("sprk_relatedproject", "_sprk_relatedproject_value"),
        ("sprk_relatedmatter", "_sprk_relatedmatter_value"),
        ("sprk_relatedcommunication", "_sprk_relatedcommunication_value"),
        ("sprk_parentdocument", "_sprk_parentdocument_value"),
    ];

    private readonly ExternalMultiRootDocumentRouteTests.Fixture _fixture;
    private readonly EmailFilingMirrorWorld _world = new();

    /// <summary>The record the contact reads: the project the email is filed to before the re-file.</summary>
    private static readonly Guid P = Project;

    public EmailDocumentFilingMirrorExternalPlaneTests(ExternalMultiRootDocumentRouteTests.Fixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
        _fixture.Principal = new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.CiamContact,
            ContactId = Guid.NewGuid(),
            Email = "external.user@example.test",
            ProjectAccess = new[] { CallerProjectAccess.FromLevel(P, ExternalAccessLevel.ViewOnly) },
            MatterAccess = new Dictionary<Guid, AccessRights>(),
            WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
        };
    }

    // ── The world: an email filed to the project the contact reads ───────────────────────────────────────────────

    /// <summary>The communication, its .eml and two attachments, all filed to <see cref="Project"/> on its direct lookup (the
    /// shape every create path writes today). The stamp world knows the records a re-file can move it to.</summary>
    private void TheEmailIsFiledToTheProject(bool targetRecordRestricted)
    {
        _world.EmailCommunication(("sprk_regardingproject", ProjectRef(Project)));
        var communication = new EntityReference("sprk_communication", CommunicationId);
        _world.EmlArchive(("sprk_project", ProjectRef(Project)));
        _world.Document(Attachment, ("sprk_relatedcommunication", communication), ("sprk_project", ProjectRef(Project)));
        _world.Document(SavedAttachment, ("sprk_parentdocument", new EntityReference("sprk_document", Eml)), ("sprk_project", ProjectRef(Project)));
        _world.Stamps
            .Add("sprk_project", Project, ("sprk_accesspermission", new OptionSetValue(Standard)))
            .Add("sprk_matter", NewMatter,
                ("sprk_accesspermission", new OptionSetValue(targetRecordRestricted ? Restricted : Standard)))
            .Add("sprk_matter", SecureMatter, ("sprk_accesspermission", new OptionSetValue(Standard)));
    }

    /// <summary>Every attempt to write a document meets another writer's change first: nothing is ever filed (a re-file that
    /// cannot finish; the retry marker is set).</summary>
    private void TheDocumentsCannotBeFiled() =>
        _world.BeforeDocumentWrite = id => _world.Directory.Write(
            "sprk_document", id, new Dictionary<string, object?> { ["sprk_documentdescription"] = Guid.NewGuid().ToString() });

    private Task<RecordOwnerResolution> ReFileToAsync(Guid matter) =>
        _world.RefileAsync(RefileOf(
            _world.Caller(ReadAndAppendTo), ("sprk_regardingproject", null), ("sprk_regardingmatter", MatterRef(matter))));

    // ── The same state, as the external plane reads it ───────────────────────────────────────────────────────────

    /// <summary>
    /// Seeds the external Web API from the world as it is NOW: each email document with the link columns it holds, the
    /// communication (not internal-only, its thread explicitly Open) with its stored Access Permission and its current filing,
    /// and a plain document of the project that is none of the email's. Returns the email documents' ids as the Web API holds
    /// them, and the plain one's.
    /// </summary>
    private (Dictionary<Guid, string> Email, string Plain) ExportTheWorld()
    {
        var data = _fixture.Data;
        var plain = data.AddDocument("projects", P, "a document of the project that is not an email's");
        var ids = EmailDocuments.ToDictionary(id => id, id => data.AddDocument("projects", P, $"email document {id}"));
        foreach (var document in EmailDocuments)
        {
            var row = _world.Row(document);
            var filingOfTheDocument = new List<(string Column, string Target, Guid Id)>();
            foreach (var (column, webColumn) in LinkColumns)
            {
                var reference = row.GetAttributeValue<EntityReference>(column);
                var text = reference is null
                    ? null
                    : ids.TryGetValue(reference.Id, out var mapped) ? mapped : reference.Id.ToString();
                data.SetColumn("sprk_documents", "sprk_documentid", ids[document], webColumn, text);
                if (reference is not null)
                    filingOfTheDocument.Add((column, reference.LogicalName, Guid.Parse(text!)));
            }

            // The same document in the filing world, as the root rule's live-parent walk reads it (a parent document or a
            // communication a document names is judged by what IT is filed to).
            data.AddFilingRow("sprk_document", Guid.Parse(ids[document]), filingOfTheDocument.ToArray());
        }

        var thread = Guid.NewGuid();
        data.AddThread(thread, (int)ThreadPrivacyState.Open);
        data.AddCommunication(CommunicationId, internalOnly: false, thread);
        data.SetColumn("sprk_communications", "sprk_communicationid", CommunicationId.ToString(), "sprk_accesspermission",
            _world.StampedAccess("sprk_communication", CommunicationId));
        // Task 154 (R1-2): the retry marker as the communication holds it now (unset: an explicit null).
        data.SetColumn("sprk_communications", "sprk_communicationid", CommunicationId.ToString(), Marker,
            _world.CommunicationRow.GetAttributeValue<DateTime?>(Marker)?.ToString("o", System.Globalization.CultureInfo.InvariantCulture));

        var filing = new List<(string Column, string Target, Guid Id)>();
        foreach (var (table, column) in RegardingFieldMap.All)
        {
            if (_world.CommunicationRow.GetAttributeValue<EntityReference>(column)?.Id is not { } record)
                continue;
            filing.Add((column, table, record));
            var type = table switch
            {
                "sprk_matter" => (ExternalGrantRootType?)ExternalGrantRootType.Matter,
                "sprk_project" => ExternalGrantRootType.Project,
                _ => null,
            };
            if (type is { } root)
            {
                if (_world.Directory.Row(table, record).GetAttributeValue<bool?>("sprk_issecure") == true)
                    data.AddSecureRoot(root, record);
                else
                    data.AddOpenRoot(root, record);
            }
        }

        data.AddFilingRow("sprk_communication", CommunicationId, filing.ToArray());
        return (ids, plain);
    }

    private async Task<string[]> ContactListAsync(string route = "projects", Guid? record = null)
    {
        using var client = _fixture.CreateAuthenticatedClient();
        var body = await client.GetFromJsonAsync<ExternalDocumentListResponse>($"/api/v1/external/{route}/{record ?? P}/documents");
        return body!.Value.Select(d => d.SprkDocumentid).ToArray();
    }

    /// <summary>Option A, condition 5: the contact reads the NEW record's list too — the matter the email is re-filed to, read
    /// through the real list path (<c>ExternalDataService.BuildDocumentListUrl</c>, the direct lookup).</summary>
    private void TheContactAlsoReadsTheMatter(Guid matter) =>
        _fixture.Principal = new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.CiamContact,
            ContactId = _fixture.Principal!.ContactId,
            Email = _fixture.Principal.Email,
            ProjectAccess = _fixture.Principal.ProjectAccess,
            MatterAccess = new Dictionary<Guid, AccessRights> { [matter] = AccessRights.Read },
            WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
        };

    private Task<string[]> MatterListAsync(Guid matter) => ContactListAsync("matters", matter);

    /// <summary>The contact opening one document of the project by itself (its content or its versions).</summary>
    private async Task<HttpResponseMessage> GetDocumentAsync(string documentId, string route)
    {
        using var client = _fixture.CreateAuthenticatedClient();
        return await client.GetAsync($"/api/v1/external/projects/{P}/documents/{documentId}/{route}");
    }

    private static string[] Of(Dictionary<Guid, string> email, string plain) =>
        email.Values.Append(plain).ToArray();

    /// <summary>The document narrowing (task 160's communication leg included), decided over the exported world for
    /// <paramref name="documents"/> alone, whatever the list filter would have shown: the seam the assistant's tools and the
    /// internal routes use. It reads the documents by id, so a document filed only to <c>sprk_related{type}</c> is decided too.</summary>
    private Task<DocumentNarrowingResult> NarrowAsync(IEnumerable<string> documents) =>
        _fixture.Data.NewService().ReadAndNarrowDocumentsAsync(documents.Select(Guid.Parse).ToList(), CancellationToken.None);

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // End to end with task 160 (a Restricted record the communication is re-filed to)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Control_BeforeAnyReFile_TheContactOfTheRecordSeesEveryEmailDocument()
    {
        TheEmailIsFiledToTheProject(targetRecordRestricted: true);
        var (email, plain) = ExportTheWorld();

        (await ContactListAsync()).Should().BeEquivalentTo(Of(email, plain),
            "must-not-fire control: these documents ARE visible to this contact until the communication leaves the record");
    }

    [Fact]
    public async Task ReFilingARestrictedRecord_ThroughToTheEnd_TheContactOfTheOldRecordSeesNoEmailDocument_AndKeepsThePlainOne()
    {
        TheEmailIsFiledToTheProject(targetRecordRestricted: true);
        TheContactAlsoReadsTheMatter(NewMatter);

        var answer = await ReFileToAsync(NewMatter);

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        foreach (var document in EmailDocuments)
        {
            Held(_world.Row(document), "sprk_matter").Should().Be(NewMatter, "the new primary, in the direct lookup");
            _world.Row(document).Attributes.ContainsKey("sprk_project").Should().BeFalse("the old record is cleared");
        }

        // The re-file route refreshes the communication's own stored value once the resolver has settled (ChildRecordEndpoints).
        await _world.Restamper.RefreshInheritedAccessPermissionAsync("sprk_communication", CommunicationId);
        _world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Restricted);

        var (email, plain) = ExportTheWorld();
        (await ContactListAsync()).Should().Equal(plain);
        email.Should().HaveCount(EmailDocuments.Length);

        // The documents are on the new matter's list path now (its direct lookup); task 160's communication leg hides them there,
        // because the communication is Restricted.
        (await MatterListAsync(NewMatter)).Should().BeEmpty("a Restricted communication hides its documents on the new record's list");
        var narrowing = await NarrowAsync(email.Values);
        foreach (var document in email.Values)
            narrowing.ReasonFor(Guid.Parse(document)).Should().Be(DocumentNarrowingReason.CommunicationHidden);
    }

    [Fact]
    public async Task Control_ReFilingAStandardRecord_ThroughToTheEnd_TheNarrowingStillShowsEveryEmailDocument()
    {
        // Must-not-fire control for the hide above: with a Standard record the same documents are on the new matter's list, so it
        // is the Restricted value that hides them.
        TheEmailIsFiledToTheProject(targetRecordRestricted: false);
        TheContactAlsoReadsTheMatter(NewMatter);

        var answer = await ReFileToAsync(NewMatter);

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        var (email, _) = ExportTheWorld();
        (await MatterListAsync(NewMatter)).Should().BeEquivalentTo(email.Values);
        var narrowing = await NarrowAsync(email.Values);
        foreach (var document in email.Values)
            narrowing.IsVisible(Guid.Parse(document)).Should().BeTrue();
    }

    [Fact]
    public async Task WhileTheReFileToARestrictedRecordIsUnfinished_TheContactOfTheOldRecordSeesNoEmailDocument()
    {
        // uac-r2 marker condition 3: the documents are still on the old record, but the communication's stored Access Permission
        // was refreshed (Restricted, from the record it is now filed to) BEFORE the marker was set, and task 160's leg reads it live.
        TheEmailIsFiledToTheProject(targetRecordRestricted: true);
        TheDocumentsCannotBeFiled();

        var answer = await ReFileToAsync(NewMatter);

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeTrue();
        _world.MarkerWrites.Should().ContainSingle();
        foreach (var document in EmailDocuments)
            Held(_world.Row(document), "sprk_project").Should().Be(Project, "the documents are still on the old record");
        _world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Restricted);

        var (_, plain) = ExportTheWorld();
        (await ContactListAsync()).Should().Equal(plain);
    }

    [Fact]
    public async Task WhileTheReFileToAStandardRecordIsUnfinished_TheMarkerHidesTheEmailDocumentsFromTheContactOfTheOldRecord()
    {
        // Review R1-2: the communication left the project for a Standard matter the contact cannot read, its documents are still
        // on the project (the retry marker is set). Nothing else hides them here: the communication is Standard, its thread Open,
        // and the matter is not secure. The marker on the communication's narrowing read is what keeps them from the contact.
        TheEmailIsFiledToTheProject(targetRecordRestricted: false);
        TheDocumentsCannotBeFiled();

        var answer = await ReFileToAsync(NewMatter);

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeTrue();
        _world.MarkerWrites.Should().ContainSingle();
        _world.CommunicationRow.GetAttributeValue<DateTime?>(Marker).Should().NotBeNull();
        foreach (var document in EmailDocuments)
            Held(_world.Row(document), "sprk_project").Should().Be(Project, "the documents are still on the old record");
        _world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Standard);

        var (email, plain) = ExportTheWorld();
        (await ContactListAsync()).Should().Equal(plain);

        var narrowing = await NarrowAsync(email.Values);
        foreach (var document in email.Values)
            narrowing.IsVisible(Guid.Parse(document)).Should().BeFalse("a set marker hides the communication's documents");
    }

    [Theory]
    [InlineData("content")]
    [InlineData("versions")]
    public async Task WhileTheReFileToAStandardRecordIsUnfinished_TheContactOfTheOldRecord_IsRefusedEachEmailDocumentOpenedByItself(
        string route)
    {
        // Review R1-2, the single-document routes: the same refusal as for a document not part of the record.
        TheEmailIsFiledToTheProject(targetRecordRestricted: false);
        TheDocumentsCannotBeFiled();

        (await ReFileToAsync(NewMatter)).DocumentFilingUnfinished.Should().BeTrue();

        var (email, plain) = ExportTheWorld();
        foreach (var document in email.Values)
        {
            using var refused = await GetDocumentAsync(document, route);
            refused.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"email document {document} while the marker is set");
        }

        using var shown = await GetDocumentAsync(plain, route);
        shown.StatusCode.Should().Be(HttpStatusCode.OK, "must-not-fire: the project's own document is not the communication's");
    }

    [Theory]
    [InlineData("content")]
    [InlineData("versions")]
    public async Task Control_BeforeAnyReFile_ACommunicationWithoutTheMarker_LeavesEachEmailDocumentOpenToTheContact(string route)
    {
        // Must-not-fire control for the refusal above: the same documents, the same contact, the marker never set.
        TheEmailIsFiledToTheProject(targetRecordRestricted: false);

        var (email, _) = ExportTheWorld();
        foreach (var document in email.Values)
        {
            using var response = await GetDocumentAsync(document, route);
            response.StatusCode.Should().Be(HttpStatusCode.OK, $"email document {document} with no marker");
        }
    }

    [Fact]
    public async Task ReFilingAStandardRecord_ThroughToTheEnd_TheDocumentsLeaveTheOldRecordsList_AndAppearOnTheNewRecordsList()
    {
        // Option A, condition 5, both sides through the real list path: the marker is clear and the documents hold the new matter
        // in their direct lookup. The old record's contact no longer sees them (they are not filed to the project: the route's
        // root rule, not the marker), and the new record's list shows each of them.
        TheEmailIsFiledToTheProject(targetRecordRestricted: false);
        TheContactAlsoReadsTheMatter(NewMatter);

        var answer = await ReFileToAsync(NewMatter);

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        _world.MarkerWrites.Should().BeEmpty();
        _world.CommunicationRow.GetAttributeValue<DateTime?>(Marker).Should().BeNull();
        foreach (var document in EmailDocuments)
            Held(_world.Row(document), "sprk_matter").Should().Be(NewMatter);

        var (email, plain) = ExportTheWorld();
        (await ContactListAsync()).Should().Equal(new[] { plain }, "the old record's list keeps only its own document");
        foreach (var document in email.Values)
        {
            using var refused = await GetDocumentAsync(document, "content");
            refused.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"email document {document} is no longer the project's");
        }

        (await MatterListAsync(NewMatter)).Should().BeEquivalentTo(email.Values, "the new record's list shows every email document");
    }

    [Fact]
    public async Task WhileTheReFileIsUnfinished_TheNewRecordsListDoesNotShowTheEmailDocuments_AndTheMarkerStillHidesThemOnTheOld()
    {
        // Option A with fix round 1: the documents could not move (the marker is set), so the new matter's list does not name
        // them, and the old record's list is still kept from them by the marker.
        TheEmailIsFiledToTheProject(targetRecordRestricted: false);
        TheContactAlsoReadsTheMatter(NewMatter);
        TheDocumentsCannotBeFiled();

        var answer = await ReFileToAsync(NewMatter);

        answer.DocumentFilingUnfinished.Should().BeTrue();
        var (_, plain) = ExportTheWorld();
        (await ContactListAsync()).Should().Equal(plain);
        (await MatterListAsync(NewMatter)).Should().BeEmpty("the documents are still on the old record");
    }

    [Fact]
    public async Task BudgetInquiryShape_AReFileOfTheMatter_LeavesTheEmailDocumentsOnTheMattersList()
    {
        // The pair names the service request (no direct column) and the email is also filed to a matter: the matter governs
        // (D-218's choice), so after the re-file each email document holds the new matter in its direct lookup and the matter's
        // list — the real list path, which reads the direct lookup only — shows it.
        var serviceRequest = Guid.Parse("15415415-0000-4000-8000-0000000002d1");
        _world.Directory.WithRecord("sprk_servicerequest", serviceRequest,
            Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.ChildBu,
            owningTeam: Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.ChildTeam);
        _world.Stamps
            .Add("sprk_servicerequest", serviceRequest, ("sprk_accesspermission", new OptionSetValue(Standard)))
            .Add("sprk_matter", OldMatter, ("sprk_accesspermission", new OptionSetValue(Standard)))
            .Add("sprk_matter", NewMatter, ("sprk_accesspermission", new OptionSetValue(Standard)));
        _world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)),
            ("sprk_regardingservicerequest", new EntityReference("sprk_servicerequest", serviceRequest)),
            ("sprk_regardingrecordid", serviceRequest.ToString()));
        _world.StandardDocuments();
        TheContactAlsoReadsTheMatter(NewMatter);

        var answer = await _world.RefileAsync(MoveTo(NewMatter, _world.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        foreach (var document in EmailDocuments)
        {
            Held(_world.Row(document), "sprk_matter").Should().Be(NewMatter, "the governing matter, in the direct lookup");
            Held(_world.Row(document), "sprk_relatedservicerequest").Should().Be(serviceRequest);
        }

        var (email, _) = ExportTheWorld();
        (await MatterListAsync(NewMatter)).Should().BeEquivalentTo(email.Values, "the matter's list shows every email document");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // uac-r2 marker window, secure case
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task WhileTheReFileToASecureRecordIsUnfinished_TheContactOfTheOldRecordSeesNoEmailDocument()
    {
        // The communication moved from a Standard record to a SECURE one the contact cannot read; the documents are still on the
        // old record (the retry marker is set). The communication's own Access Permission stays Standard (a secure record is a
        // container isolation, not a Restricted value), so only the root rule's read of the communication's live filing can
        // keep these documents from the contact.
        TheEmailIsFiledToTheProject(targetRecordRestricted: false);
        TheDocumentsCannotBeFiled();

        var answer = await ReFileToAsync(SecureMatter);

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeTrue();
        _world.MarkerWrites.Should().ContainSingle();
        foreach (var document in EmailDocuments)
            Held(_world.Row(document), "sprk_project").Should().Be(Project, "the documents are still on the old record");

        var (_, plain) = ExportTheWorld();
        (await ContactListAsync()).Should().Equal(plain);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Secondary records (review S11)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmailDocumentsFiledToSecondaryRecords_AreShownByTheNarrowing_WhenTheCommunicationIsStandard_AndHiddenWhenItIsRestricted(
        bool communicationRestricted)
    {
        // The communication is filed to a matter (the primary) AND to a project (a secondary record). Option A: the mirror puts
        // the matter in each email document's direct lookup and the project in sprk_relatedproject. The external record lists
        // read the DIRECT typed lookup only (ExternalDataService.BuildDocumentListUrl; notes/154-mirror-notes.md §4), so the
        // primary's list shows the documents (asserted at list level), and a contact of the secondary record only is decided by
        // the narrowing, which follows the communication's own Access Permission.
        _world.EmailCommunication(("sprk_regardingmatter", MatterRef(OldMatter)));
        _world.StandardDocuments();
        _world.Stamps
            .Add("sprk_project", Project, ("sprk_accesspermission", new OptionSetValue(communicationRestricted ? Restricted : Standard)))
            .Add("sprk_matter", NewMatter, ("sprk_accesspermission", new OptionSetValue(Standard)));
        TheContactAlsoReadsTheMatter(NewMatter);

        var answer = await _world.RefileAsync(RefileOf(
            _world.Caller(ReadAndAppendTo), ("sprk_regardingmatter", MatterRef(NewMatter)), ("sprk_regardingproject", ProjectRef(Project))));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        foreach (var document in EmailDocuments)
        {
            Held(_world.Row(document), "sprk_matter").Should().Be(NewMatter, "the primary, in the direct lookup");
            Held(_world.Row(document), "sprk_relatedproject").Should().Be(Project, "the secondary record goes to its related column");
        }

        // The re-file route refreshes the communication's own stored value after it settles (ChildRecordEndpoints).
        await _world.Restamper.RefreshInheritedAccessPermissionAsync("sprk_communication", CommunicationId);
        _world.StampedAccess("sprk_communication", CommunicationId).Should().Be(communicationRestricted ? Restricted : Standard);

        var (email, plain) = ExportTheWorld();
        if (communicationRestricted)
            (await MatterListAsync(NewMatter)).Should().BeEmpty("a Restricted communication hides its documents on the primary's list");
        else
            (await MatterListAsync(NewMatter)).Should().BeEquivalentTo(email.Values, "the primary's list shows every email document");

        var narrowing = await NarrowAsync(email.Values.Append(plain));

        narrowing.IsVisible(Guid.Parse(plain)).Should().BeTrue("a document that is not an email's is never narrowed by the communication");
        foreach (var document in email.Values)
        {
            if (communicationRestricted)
                narrowing.ReasonFor(Guid.Parse(document)).Should().Be(
                    DocumentNarrowingReason.CommunicationHidden, "a Restricted communication hides its documents from every external contact");
            else
                narrowing.IsVisible(Guid.Parse(document)).Should().BeTrue("a Standard communication on an Open thread hides nothing");
        }
    }
}
