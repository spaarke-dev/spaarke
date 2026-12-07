// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 part 3b (owner ruling 2; uac-r2 conditions b-e) — the review panel's
//     Confirm and Undo change a communication's association status ALONE through PATCH /api/communications/{id}/filing: the
//     caller's own PATCH (OwnedChildWrite.PlainUpdateAsync), the email-document mirror around it as the person. Resolved files
//     the email's documents with C (M5 asked before anything is written; a document the person cannot Write is left behind and
//     counted in the 200 body); an Undo value moves nothing; a PATCH Dataverse refuses is the route's own 403 and runs no mirror.
//
// The REAL filing route, the REAL resolver and the REAL mirror run over EmailFilingMirrorWorld (Dataverse, the index queue and the
// caller's rights are the only doubles, ADR-038 §4). The filter-level cases (the one 403, the 400s, before any write) are in
// CommunicationStatusOnlyFilingAuthorizationContractTests.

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
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Tests.DataMutation.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class CommunicationStatusOnlyFilingPatchTests
{
    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    private readonly EmailFilingMirrorWorld _world = new();

    public CommunicationStatusOnlyFilingPatchTests()
    {
        // The private-message write guard's read (fm task 056) answered from the world: C is an ordinary message.
        _world.AppOnly.AnsweringTheGuardFrom(q => _world.Directory.Answer(q));
    }

    /// <summary>C, suggested to the new matter (its regarding written, not confirmed), with its email documents filed to nothing.</summary>
    private void SuggestedWithItsDocumentsUnfiled()
    {
        _world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)));
        _world.EmlArchive();
        _world.Document(Attachment, EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef));
        _world.Document(SavedAttachment, ("sprk_parentdocument", new EntityReference("sprk_document", Eml)));
    }

    private SecureChildOwnershipAiToolTests.ScriptedUserClient User()
    {
        var user = new SecureChildOwnershipAiToolTests.ScriptedUserClient(OwnershipDirectory.CallerUserId);
        user.OnPatch = _world.Directory.ApplyPatch;
        return user;
    }

    private Task<IResult> StatusPatchAsync(SecureChildOwnershipAiToolTests.ScriptedUserClient user, int? status) =>
        CommunicationEndpoints.RefileCommunicationAsync(
            CommunicationId,
            JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["sprk_associationstatus"] = status }),
            user, _world.Resolver, _world.Restamper, _world.Children,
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

    private static int? Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode;

    private static string Body(IResult result) =>
        result is ProblemHttpResult problem ? JsonSerializer.Serialize(problem.ProblemDetails) : string.Empty;

    private static int LeftBehind(IResult result) =>
        result.Should().BeOfType<Ok<ChildRecordEndpoints.CommunicationStatusChanged>>().Subject.Value!.DocumentsLeftBehind;

    private int? StatusHeld() => _world.CommunicationRow.GetAttributeValue<OptionSetValue>("sprk_associationstatus")?.Value;

    private static bool WritesTheStatus(SecureChildOwnershipAiToolTests.ScriptedUserClient user) =>
        user.Patches.Any(p => p.Body.Contains("sprk_associationstatus", StringComparison.Ordinal));

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // uac-r2 must-not-fire: the Confirm is written, and the documents follow
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Resolved_ByAWriteCaller_Is200_TheStatusIsWritten_AndTheDocumentsFollow()
    {
        SuggestedWithItsDocumentsUnfiled();
        var user = User();

        var result = await StatusPatchAsync(user, AssociationStatusCodes.Resolved);

        Status(result).Should().Be(StatusCodes.Status200OK, Body(result));
        LeftBehind(result).Should().Be(0);
        StatusHeld().Should().Be(AssociationStatusCodes.Resolved, "the caller's own PATCH wrote it");
        WritesTheStatus(user).Should().BeTrue("the status is the caller's own update (uac-r2 condition c)");
        foreach (var document in EmailDocuments)
            Held(_world.Row(document), "sprk_matter").Should().Be(NewMatter, $"{document} follows the confirmed filing");
    }

    [Fact]
    public async Task Resolved_ADocumentTheCallerCannotWrite_Is200_TheStatusStands_AndThatDocumentIsLeftBehindAndCounted()
    {
        SuggestedWithItsDocumentsUnfiled();
        var user = User();
        user.GetOverride = path =>
            path.Contains("RetrievePrincipalAccess", StringComparison.Ordinal) && path.Contains(Attachment.ToString(), StringComparison.OrdinalIgnoreCase)
                ? DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new { AccessRights = "ReadAccess,AppendToAccess" }))
                : null;

        var result = await StatusPatchAsync(user, AssociationStatusCodes.Resolved);

        Status(result).Should().Be(StatusCodes.Status200OK, Body(result));
        LeftBehind(result).Should().Be(1, "the panel never claims everything was filed");
        StatusHeld().Should().Be(AssociationStatusCodes.Resolved, "the status stands");
        Held(_world.Row(Attachment), "sprk_matter").Should().BeNull("the document the person cannot Write is left behind");
        Held(_world.Row(Eml), "sprk_matter").Should().Be(NewMatter);
        Held(_world.Row(SavedAttachment), "sprk_matter").Should().Be(NewMatter);
    }

    [Theory]
    [InlineData(AssociationStatusCodes.Suggested)]
    [InlineData(AssociationStatusCodes.PendingReview)]
    [InlineData(null)]
    public async Task AnUndoValue_Is200_TheStatusIsWritten_AndNoDocumentMoves(int? undo)
    {
        // Condition e: an Undo moves nothing back (an unconfirmed status makes the mirror write nothing).
        _world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)));
        _world.StandardDocuments(); // C's documents on the old matter (filed before), the hand-linked one too
        var versions = EmailDocuments.ToDictionary(d => d, d => _world.Directory.Version("sprk_document", d));
        var user = User();

        var result = await StatusPatchAsync(user, undo);

        Status(result).Should().Be(StatusCodes.Status200OK, Body(result));
        LeftBehind(result).Should().Be(0);
        StatusHeld().Should().Be(undo);
        WritesTheStatus(user).Should().BeTrue();
        _world.DocumentWrites.Should().BeEmpty("no document moves on an Undo");
        _world.MarkerWrites.Should().BeEmpty();
        foreach (var document in EmailDocuments)
            _world.Directory.Version("sprk_document", document).Should().Be(versions[document]);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // uac-r2 must-fire: refused, nothing written
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Resolved_WhereATargetLacksAppendTo_Is404_AndNothingIsWritten_NeitherTheStatusNorADocument()
    {
        // Condition d (M5, before the write): the record the documents would be filed to is one the person may not append to.
        SuggestedWithItsDocumentsUnfiled();
        var user = User();
        user.NoAppendTo.Add(NewMatter);

        var result = await StatusPatchAsync(user, AssociationStatusCodes.Resolved);

        Status(result).Should().Be(StatusCodes.Status404NotFound, Body(result));
        user.Patches.Should().BeEmpty("nothing is written, the status included");
        StatusHeld().Should().Be(AssociationStatusCodes.Suggested);
        _world.DocumentWrites.Should().BeEmpty();
        _world.MarkerWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task Resolved_DataverseRefusesTheCallersPatch_IsTheRoutesOwn403_AndTheMirrorDoesNotRun()
    {
        SuggestedWithItsDocumentsUnfiled();
        var user = User();
        user.PatchStatus = StatusCodes.Status403Forbidden;

        var result = await StatusPatchAsync(user, AssociationStatusCodes.Resolved);

        Status(result).Should().Be(StatusCodes.Status403Forbidden, Body(result));
        StatusHeld().Should().Be(AssociationStatusCodes.Suggested);
        _world.DocumentWrites.Should().BeEmpty("the mirror runs only after the caller's PATCH was written");
        _world.MarkerWrites.Should().BeEmpty();
        foreach (var document in EmailDocuments)
            Held(_world.Row(document), "sprk_matter").Should().BeNull();
    }
}
