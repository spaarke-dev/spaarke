// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 part 3 (gap 2; owner 2026-12-06, option A) — a change of a communication's
//     regarding lookup that is no ownership parent (an organization) and that reaches RecordOwnershipResolver.ReparentAsync (a
//     filing PATCH that CLEARS it) runs the email-document mirror's session, as a parent move does; a change that moves none of
//     the communication's regarding lookups runs none.
//
// The REAL filing route, the REAL resolver and the REAL mirror run over EmailFilingMirrorWorld (Dataverse, the index queue and the
// caller's rights are the only doubles, ADR-038 §4).

using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Tests.DataMutation.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingMirrorNonParentRefileTests
{
    private static readonly Guid Organization = Guid.Parse("15415415-0000-4000-8000-000000000601");

    /// <summary>An email document of C filed to a record C was never filed to (filed on its own).</summary>
    private static readonly Guid OwnDocument = Guid.Parse("15415415-0000-4000-8000-000000000602");

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    private static EntityReference OrganizationRef => new("sprk_organization", Organization);

    private readonly EmailFilingMirrorWorld _world = new();

    public EmailDocumentFilingMirrorNonParentRefileTests()
    {
        _world.Directory.WithRecord("sprk_organization", Organization, OwnershipDirectory.ChildBu);

        // The private-message write guard's read (fm task 056) answered from the world: C is an ordinary message.
        _world.AppOnly.AnsweringTheGuardFrom(q => _world.Directory.Answer(q));

        // C filed to the old matter and the organization (confirmed).
        _world.EmailCommunication(("sprk_regardingmatter", MatterRef(OldMatter)), ("sprk_regardingorganization", OrganizationRef));
    }

    /// <summary>C's email documents, each holding C's filing as the shared mapping gives it: the matter direct, the organization
    /// in its related column.</summary>
    private void DocumentsAlignedToTheMatterAndTheOrganization()
    {
        _world.EmlArchive(("sprk_matter", MatterRef(OldMatter)), ("sprk_relatedorganization", OrganizationRef));
        _world.Document(Attachment,
            ("sprk_relatedcommunication", CommunicationRef), EmailAttachmentSource,
            ("sprk_matter", MatterRef(OldMatter)), ("sprk_relatedorganization", OrganizationRef));
        _world.Document(SavedAttachment,
            ("sprk_parentdocument", new EntityReference("sprk_document", Eml)),
            ("sprk_matter", MatterRef(OldMatter)), ("sprk_relatedorganization", OrganizationRef));
    }

    /// <summary>C's email documents filed to the old matter only (they follow C, and lack its organization).</summary>
    private void DocumentsOnTheMatterOnly()
    {
        _world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        _world.Document(Attachment,
            ("sprk_relatedcommunication", CommunicationRef), EmailAttachmentSource, ("sprk_matter", MatterRef(OldMatter)));
    }

    /// <summary>Every column THE shared mapping gives C's filing as stored now, on <paramref name="document"/>.</summary>
    private void ShouldHoldTheCommunicationsFiling(Guid document)
    {
        var targets = Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.TargetsOf(_world.CommunicationRow);
        targets.Should().NotBeNull("C's filing is confirmed");
        foreach (var (column, target) in targets!)
            Held(_world.Row(document), column).Should().Be(target?.Id, $"{column} of {document} holds C's filing");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Through the filing PATCH (a person)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private SecureChildOwnershipAiToolTests.ScriptedUserClient User()
    {
        var user = new SecureChildOwnershipAiToolTests.ScriptedUserClient(OwnershipDirectory.CallerUserId);
        user.OnPatch = _world.Directory.ApplyPatch;
        return user;
    }

    private Task<IResult> FilingPatchAsync(SecureChildOwnershipAiToolTests.ScriptedUserClient user, Dictionary<string, object?> payload) =>
        CommunicationEndpoints.RefileCommunicationAsync(
            CommunicationId, JsonSerializer.SerializeToElement(payload), user, _world.Resolver, _world.Restamper, _world.Children,
            new Mock<IGenericEntityService>().AnsweringTheGuardFrom(q => _world.Directory.Answer(q)).Object,
            signalTrigger: null, CallerContext(), NullLogger<Program>.Instance, CancellationToken.None);

    private HttpContext CallerContext() => new DefaultHttpContext
    {
        RequestServices = new ServiceCollection().AddSingleton(_world.NewMirror()).BuildServiceProvider(),
        User = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("oid", OwnershipDirectory.CallerOid.ToString()),
            new Claim("http://schemas.microsoft.com/identity/claims/objectidentifier", OwnershipDirectory.CallerOid.ToString()),
        }, "test")),
    };

    private static Dictionary<string, object?> ClearTheOrganization() =>
        new() { ["sprk_RegardingOrganization@odata.bind"] = null };

    private static int? Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode;

    private static string Body(IResult result) =>
        result is ProblemHttpResult problem ? JsonSerializer.Serialize(problem.ProblemDetails) : string.Empty;

    [Fact]
    public async Task TheFilingPatch_ClearingTheOrganization_ClearsItOnEachDocumentThatFollows()
    {
        // Must fire (gap 2): the clear reaches ReparentAsync as a change that moves no parent. Before task 158 part 3 the mirror
        // never began there, so the documents kept the old sprk_relatedorganization.
        DocumentsAlignedToTheMatterAndTheOrganization();

        var result = await FilingPatchAsync(User(), ClearTheOrganization());

        Status(result).Should().Be(StatusCodes.Status204NoContent, Body(result));
        Held(_world.CommunicationRow, "sprk_regardingorganization").Should().BeNull("the communication's clear landed");
        foreach (var document in EmailDocuments)
        {
            Held(_world.Row(document), "sprk_relatedorganization").Should().BeNull($"{document} follows C");
            Held(_world.Row(document), "sprk_matter").Should().Be(OldMatter, "the governing record stays");
            ShouldHoldTheCommunicationsFiling(document);
        }

        _world.MarkerWrites.Should().BeEmpty("a finished alignment marks nothing");
    }

    [Fact]
    public async Task TheFilingPatch_ClearingTheOrganization_LeavesADocumentFiledOnItsOwnUntouched()
    {
        // Must not fire: a document of C filed to a record C was never filed to does not follow C (uac-r2 gate F1), so the
        // session never writes it — it keeps the organization and its project.
        DocumentsAlignedToTheMatterAndTheOrganization();
        _world.Document(OwnDocument, EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef),
            ("sprk_project", ProjectRef(OtherProject)), ("sprk_relatedorganization", OrganizationRef));
        var own = _world.Directory.Version("sprk_document", OwnDocument);

        var result = await FilingPatchAsync(User(), ClearTheOrganization());

        Status(result).Should().Be(StatusCodes.Status204NoContent, Body(result));
        _world.Directory.Version("sprk_document", OwnDocument).Should().Be(own, "no write of any kind reaches it");
        _world.DocumentWrites.Should().NotContain(w => w.Id == OwnDocument);
        Held(_world.Row(OwnDocument), "sprk_project").Should().Be(OtherProject);
        Held(_world.Row(OwnDocument), "sprk_relatedorganization").Should().Be(Organization);
        Held(_world.Row(Eml), "sprk_relatedorganization").Should().BeNull("the .eml follows C");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Through ReparentAsync directly: a change that moves no regarding lookup runs no session
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AReparent_ClearingTheOrganization_AsksThePersonsRightsBeforeTheWrite_AndAlignsTheDocuments()
    {
        // The control of the next case (must fire): the same world and the same person, a change that clears a regarding lookup —
        // the session asks the person's Read and AppendTo on the record the documents would be filed to, then aligns them.
        DocumentsAlignedToTheMatterAndTheOrganization();

        var answer = await _world.RefileAsync(
            RefileOf(_world.Caller(AccessRights.Read | AccessRights.AppendTo), ("sprk_regardingorganization", null)));

        answer.IsRefused.Should().BeFalse();
        answer.DocumentFilingUnfinished.Should().BeFalse();
        _world.RightsAsked.Should().Contain(("sprk_matters", OldMatter));
        Held(_world.Row(Eml), "sprk_relatedorganization").Should().BeNull();
        _world.DocumentWrites.Should().Contain(w => w.Id == Eml && w.Applied);
    }

    [Fact]
    public async Task AReparent_ThatMovesNoRegardingLookup_RunsNoSession()
    {
        // Must not fire: a change whose only cleared column is no lookup (a generic writer's cleared text column) moves none of C's
        // filing. With the documents lacking C's organization, a session would ask the person's rights before the write; none is
        // asked, no document is written and no marker is set — the outcome is the resolver's as before.
        DocumentsOnTheMatterOnly();
        var eml = _world.Directory.Version("sprk_document", Eml);

        var answer = await _world.RefileAsync(
            RefileOf(_world.Caller(AccessRights.Read | AccessRights.AppendTo), ("sprk_regardingrecordname", null)));

        answer.IsRefused.Should().BeFalse();
        answer.DocumentFilingUnfinished.Should().BeFalse();
        answer.ParentsUnchanged.Should().BeTrue();
        _world.RightsAsked.Should().BeEmpty("no session asked the person anything");
        _world.DocumentRightsAsked.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
        _world.MarkerWrites.Should().BeEmpty();
        _world.Directory.Version("sprk_document", Eml).Should().Be(eml);
        Held(_world.Row(Eml), "sprk_relatedorganization").Should().BeNull("nothing aligned it");
    }
}
