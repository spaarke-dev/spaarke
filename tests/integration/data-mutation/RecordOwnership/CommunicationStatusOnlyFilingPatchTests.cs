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
using Sprk.Bff.Api.Services.Communication;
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
        // Condition e: an Undo moves nothing (an unconfirmed status makes the mirror write nothing). Fix round 1 (finding 9): the
        // documents are filed to NOTHING, which is within any prior, so each one FOLLOWS C — a mirror that read the Undo value as
        // confirmed would file them to the new matter; one filed on its own would prove nothing.
        _world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)));
        _world.EmlArchive();
        _world.Document(Attachment, EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef));
        _world.Document(SavedAttachment, ("sprk_parentdocument", new EntityReference("sprk_document", Eml)));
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
    // Fix round 1, finding 1, as fix round 3 decided it: a status change on a MARKED communication finishes, and its marker is
    // PARKED (kept as it is) — its prior is the repair the confirm that brings C back needs
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>When the marker was first set (long before any run here).</summary>
    private static readonly DateTime MarkerFirstSet = new(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);

    /// <summary>A marker naming <see cref="OldMatter"/> as C's prior filing and the .eml as still pending.</summary>
    private static string MarkerLeavingTheEmlPending() =>
        EmailDocumentFilingPendingMarker.Serialize(MarkerFirstSet, [MatterRef(OldMatter)], [Eml]).Value!;

    private string? MarkerHeld() => _world.CommunicationRow.GetAttributeValue<string>(Marker);

    [Theory]
    [InlineData(AssociationStatusCodes.Suggested)]
    [InlineData(AssociationStatusCodes.PendingReview)]
    [InlineData(null)]
    public async Task AnUndo_OfAMarkedResolvedC_Is200_ItsMarkerIsParkedAsItIs_AndTheRetryJobSkipsIt(int? undo)
    {
        // C was re-filed OldMatter -> NewMatter and confirmed; the .eml could not follow and is pending in the marker.
        var marker = MarkerLeavingTheEmlPending();
        _world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)), (Marker, (object)marker));
        _world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        var user = User();

        var result = await StatusPatchAsync(user, undo);

        // Round 1 answered 200 and CLEARED the marker, which threw away its prior: after a re-confirm the .eml on OldMatter read
        // as filed on its own and never moved. The change is finished for the writer; the marker is not written.
        Status(result).Should().Be(StatusCodes.Status200OK, Body(result));
        LeftBehind(result).Should().Be(0);
        StatusHeld().Should().Be(undo);
        MarkerHeld().Should().Be(marker, "the marker is parked, not cleared");
        _world.MarkerWrites.Should().BeEmpty("no write of the marker");
        _world.DocumentWrites.Should().BeEmpty("an Undo moves no document");
        Held(_world.Row(Eml), "sprk_matter").Should().Be(OldMatter);

        // The retry finds it parked: no session, nothing written.
        (await _world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None))
            .Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Parked);
        _world.MarkerWrites.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
        MarkerHeld().Should().Be(marker);
    }

    [Theory]
    [InlineData(AssociationStatusCodes.Suggested)]
    [InlineData(null)]
    public async Task AnUndo_ThenAReConfirm_MovesTheDocumentLeftOnTheOldRecord_AndThenClearsTheMarker(int? undo)
    {
        // Must fire (fix round 3). The .eml was left on OldMatter when C moved to NewMatter and is pending in the marker. Undo,
        // then Confirm: the confirm's mirror reads the parked marker's prior (OldMatter), so the .eml follows C to NewMatter.
        // On round 1's code the Undo cleared the marker, and the re-confirm left the .eml on OldMatter for good.
        _world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)), (Marker, (object)MarkerLeavingTheEmlPending()));
        _world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        var user = User();

        var undone = await StatusPatchAsync(user, undo);
        var confirmed = await StatusPatchAsync(user, AssociationStatusCodes.Resolved);

        Status(undone).Should().Be(StatusCodes.Status200OK, Body(undone));
        Status(confirmed).Should().Be(StatusCodes.Status200OK, Body(confirmed));
        LeftBehind(confirmed).Should().Be(0);
        StatusHeld().Should().Be(AssociationStatusCodes.Resolved);
        Held(_world.Row(Eml), "sprk_matter").Should().Be(NewMatter, "the email and its documents are filed alike again");
        MarkerHeld().Should().BeNull("the re-confirm finished the repair");
    }

    [Fact]
    public async Task AnUndo_OfAResolvedCWhoseMarkerThisMirrorCannotRead_LeavesThatMarkerAsItIs()
    {
        // Finding 3: a marker another writer wrote that this mirror cannot read was wiped by round 1's clear. It is never written.
        const string unreadable = "{written by another writer";
        _world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)), (Marker, (object)unreadable));
        _world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        var user = User();

        var result = await StatusPatchAsync(user, AssociationStatusCodes.Suggested);

        Status(result).Should().Be(StatusCodes.Status200OK, Body(result));
        StatusHeld().Should().Be(AssociationStatusCodes.Suggested);
        MarkerHeld().Should().Be(unreadable);
        _world.MarkerWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task TheRetryOfAMarkedC_ThatIsNoLongerConfirmed_IsParked_ItsMarkerStays_AndNothingMoves()
    {
        var marker = MarkerLeavingTheEmlPending();
        _world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)),
            (Marker, (object)marker));
        _world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));

        var outcome = await _world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Parked);
        MarkerHeld().Should().Be(marker);
        _world.MarkerWrites.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
        Held(_world.Row(Eml), "sprk_matter").Should().Be(OldMatter);
    }

    [Fact]
    public async Task TheRetryOfAMarkedC_ThatIsNoLongerAnEmail_IsParked_ItsMarkerStays_AndNothingMoves()
    {
        var marker = MarkerLeavingTheEmlPending();
        _world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)),
            ("sprk_communicationtype", new OptionSetValue(100000001)),
            (Marker, (object)marker));
        _world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));

        var outcome = await _world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Parked);
        MarkerHeld().Should().Be(marker);
        _world.MarkerWrites.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task Resolved_OfASuggestedC_ThatCarriesAMarker_Is200_ThePendingDocumentFollows_AndTheMarkerIsCleared()
    {
        // Finding 9: the Suggested -> Resolved transition with a marker present. The .eml is pending on the marker's prior.
        _world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)),
            (Marker, (object)MarkerLeavingTheEmlPending()));
        _world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        _world.Document(Attachment, EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef));
        var user = User();

        var result = await StatusPatchAsync(user, AssociationStatusCodes.Resolved);

        Status(result).Should().Be(StatusCodes.Status200OK, Body(result));
        LeftBehind(result).Should().Be(0);
        StatusHeld().Should().Be(AssociationStatusCodes.Resolved);
        Held(_world.Row(Eml), "sprk_matter").Should().Be(NewMatter, "the pending .eml was filed within the marker's prior");
        Held(_world.Row(Attachment), "sprk_matter").Should().Be(NewMatter, "a document filed to nothing follows the confirm");
        MarkerHeld().Should().BeNull();
    }

    [Fact]
    public async Task Resolved_WhoseDocumentsCannotAllBeFiled_Is409_AndItsWordsSayTheChangeWasSaved_NotReFiled()
    {
        // Finding 8: a status-only change is no re-file; the 409 must not say "re-filed".
        SuggestedWithItsDocumentsUnfiled();
        _world.BeforeDocumentWrite = id =>
        {
            if (id == Eml)
                _world.Directory.Write("sprk_document", id, new Dictionary<string, object?> { ["sprk_documentdescription"] = Guid.NewGuid().ToString() });
        };

        var result = await StatusPatchAsync(User(), AssociationStatusCodes.Resolved);

        Status(result).Should().Be(StatusCodes.Status409Conflict, Body(result));
        var detail = result.Should().BeOfType<ProblemHttpResult>().Subject.ProblemDetails.Detail;
        detail.Should().Contain("was saved").And.Contain(EmailDocumentFilingMirror.UnfinishedReasonCode);
        detail.Should().NotContain("re-filed");
        StatusHeld().Should().Be(AssociationStatusCodes.Resolved, "the status stands");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Fix round 1, finding 4(e): the Undo's clear of the filing counts the documents it left behind
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The Undo's first step, as the panel sends it: C's primary matter and its regarding pair cleared.</summary>
    private Task<IResult> ClearTheFilingAsync(SecureChildOwnershipAiToolTests.ScriptedUserClient user) =>
        CommunicationEndpoints.RefileCommunicationAsync(
            CommunicationId,
            JsonSerializer.SerializeToElement(new Dictionary<string, object?>
            {
                ["sprk_regardingrecordid"] = null,
                ["sprk_regardingrecordname"] = null,
                ["sprk_RegardingMatter@odata.bind"] = null,
            }),
            user, _world.Resolver, _world.Restamper, _world.Children,
            new Mock<IGenericEntityService>().AnsweringTheGuardFrom(q => _world.Directory.Answer(q)).Object,
            signalTrigger: null, CallerContext(), NullLogger<Program>.Instance, CancellationToken.None);

    /// <summary>C (Resolved) filed to the new matter, with its email documents filed with it.</summary>
    private void ConfirmedWithItsDocumentsFiled()
    {
        _world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)));
        _world.EmlArchive(("sprk_matter", MatterRef(NewMatter)));
        _world.Document(Attachment, EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef),
            ("sprk_matter", MatterRef(NewMatter)));
        _world.Document(SavedAttachment, ("sprk_parentdocument", new EntityReference("sprk_document", Eml)),
            ("sprk_matter", MatterRef(NewMatter)));
    }

    [Fact]
    public async Task TheUndosClear_LeavingADocumentTheCallerCannotWrite_Is200_AndCountsIt_TheOthersAreUnfiled()
    {
        ConfirmedWithItsDocumentsFiled();
        var user = User();
        user.GetOverride = path =>
            path.Contains("RetrievePrincipalAccess", StringComparison.Ordinal) && path.Contains(Attachment.ToString(), StringComparison.OrdinalIgnoreCase)
                ? DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new { AccessRights = "ReadAccess,AppendToAccess" }))
                : null;

        var result = await ClearTheFilingAsync(user);

        // Before the fix: 204, so the panel could not say a document stayed where it was.
        Status(result).Should().Be(StatusCodes.Status200OK, Body(result));
        LeftBehind(result).Should().Be(1);
        Held(_world.Row(Attachment), "sprk_matter").Should().Be(NewMatter, "the document the person cannot Write is left (G5)");
        Held(_world.Row(Eml), "sprk_matter").Should().BeNull("a document that follows C is un-filed with it");
        Held(_world.Row(SavedAttachment), "sprk_matter").Should().BeNull();
    }

    [Fact]
    public async Task TheUndosClear_LeavingNothingBehind_Is204_AsBefore()
    {
        ConfirmedWithItsDocumentsFiled();

        var result = await ClearTheFilingAsync(User());

        Status(result).Should().Be(StatusCodes.Status204NoContent, Body(result));
        foreach (var document in EmailDocuments)
            Held(_world.Row(document), "sprk_matter").Should().BeNull($"{document} follows C, so it is un-filed with it");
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
