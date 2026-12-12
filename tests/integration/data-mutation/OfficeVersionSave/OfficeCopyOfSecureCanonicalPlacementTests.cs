// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/OfficeVersionSave/**`
//   - Justification: spaarkeai-word-add-in-r1 task 162 (#4105; uac-r2 2026-12-11, option (a)) — an editable copy of a SECURE
//     document is stored in its canonical's secure container (filed to the pick, owned Secure), or refused before any write; a
//     caller who may not read the canonical gets an independent document that reveals nothing of it. SPE permissions are
//     additive-only, so a secure-owned copy in a shared container cannot be undone. Closed test set:
//     projects/spaarkeai-word-add-in-r1/notes/162-notes.md.

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Documents;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Tests.Api.Office;
using Sprk.Bff.Api.Tests.Shared.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// Task 162 over the shared Office version-save host: the REAL route, <c>OfficeService</c>, content dedup, container resolver and
/// persistence. The pick is a matter that is not secure (the configured default container); the canonical's container is claimed
/// by a secure project when a test says so (<see cref="OfficeVersionSaveWorld.AnswersSecureContainerClaimants"/>). The owner is
/// the host's ownership double; the caller's rights on the canonical are the world's caller-rights facts.
/// </summary>
/// <remarks>
/// <para><b>Hashes.</b> Under <see cref="OfficeVersionSaveWorld.UsesSpeQuickXorHash"/> the world's SPE hash is the real
/// <c>quickXorHash</c>, so the lookups before and after the upload find the same canonical. Without it (the default), the SPE hash
/// is a stand-in the local hash never equals: a canonical seeded with the stand-in is found only AFTER the upload, and one seeded
/// with the real hash only BEFORE it.</para>
/// <para><b>Host.</b> <see cref="OfficeCopyOfSecureCanonicalHost"/>: the shared host plus a log capture, for the recycle-bin
/// alert and the hash-glitch code (ids and a stable code only). One host for the class.</para>
/// </remarks>
[Trait("status", "task-162-word-add-in-r1")]
public sealed class OfficeCopyOfSecureCanonicalPlacementTests
    : SharedHostTest<OfficeCopyOfSecureCanonicalHost>, IClassFixture<OfficeCopyOfSecureCanonicalHost>
{
    public OfficeCopyOfSecureCanonicalPlacementTests(OfficeCopyOfSecureCanonicalHost fixture)
        : base(fixture)
    {
    }

    /// <summary>EmailProcessing:DefaultContainerId of the Office test host: the pick's (a matter that is not secure) container.</summary>
    private const string PickContainer = "b!test-office-save-drive";
    private const string CanonicalDrive = "b!secure-canonical-162";
    private const string CanonicalFileName = "Original.txt";
    private const string CopyFileName = "Copy.txt";
    private static readonly byte[] Content = Encoding.UTF8.GetBytes("Plain notes the stamper passes through unchanged (task 162).");
    private static readonly Guid SecureProject = Guid.Parse("16200000-0000-4000-8000-0000000000a1");
    private static readonly Guid SecureTeam = Guid.Parse("16200000-0000-4000-8000-0000000000f5");
    private static readonly Guid SecureAgreement = Guid.Parse("16200000-0000-4000-8000-0000000000a2");

    // ── Must fire: option (a), the copy is stored in the canonical's secure container ─────────────────────────────────────────

    [Fact]
    public async Task ASecureCanonical_TheCallerMayReadIt_TheCopyIsStoredInTheCanonicalsSecureContainer_OwnedSecure_Linked_FiledToThePick()
    {
        var world = NewWorld(realHash: true, claimed: true);
        var (canonicalId, _) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        SecureWhenTheCanonicalIsAParent(canonicalId);
        var save = OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content);

        var response = await PostAsync(save);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var created = world.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.ContainerId.Should().Be(CanonicalDrive, "the canonical's own secure container").And.NotBe(PickContainer);
        created.OwningTeamId.Should().Be(SecureTeam);
        created.Association!.RecordId.Should().Be(save.TargetEntity!.EntityId, "filed to the pick");
        var copy = world.Documents.Values.Single(r => r.Id != canonicalId);
        copy.DriveId.Should().Be(CanonicalDrive, "the upload's drive is the canonical's");
        copy.CanonicalDocumentId.Should().Be(canonicalId, "linked to its canonical");
        OfficeVersionSaveWorld.PayloadValue(world.FinalizationPayloads.Should().ContainSingle().Subject, "ContainerId")
            .Should().Be(CanonicalDrive, "the job's payload carries the same container");
    }

    // ── Gate F1 (option A): the copy is linked to the secure record S in its create, and so passes the document-pointer check ──

    /// <summary>
    /// Gate F1 (i): the copy placed in the canonical's secure container is created with <c>sprk_relatedproject</c> = S (the secure
    /// project that claims the container), in the create, and its pointer passes the production pointer check
    /// (<see cref="RecordContainerResolver.IsDocumentPointerContainerAllowedAsync(Guid, string?, string?, CancellationToken)"/>).
    /// The row is read with the links its create wrote (the test-world switch applies to seeded rows only).
    /// </summary>
    [Fact]
    public async Task ACopyPlacedInTheCanonicalsSecureContainer_IsLinkedToTheSecureRecordInItsCreate_AndPassesThePointerCheck()
    {
        var (world, copy) = await SaveACopyPlacedInTheCanonicalsSecureContainerAsync();

        var created = world.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.RelatedFiling.Should().ContainSingle("only S, server-written")
            .Which.Should().Be(new DocumentAssociationBind(
                DocumentLinkFields.All.Single(f => f.LogicalName == "sprk_relatedproject"), SecureProject));
        created.Association!.Field.LogicalName.Should().Be("sprk_matter", "still filed to the pick");
        copy.CreatedBySave.Should().BeTrue();
        copy.OtherFilingLinks.Should().ContainKey("sprk_relatedproject");
        copy.OtherFilingLinks.Should().NotContainKey("sprk_project", "the switch for seeded rows did not touch the created row");

        (await PointerAllowedAsync(copy.Id, copy.DriveId, copy.ItemId)).Should().BeTrue("the copy hangs off S through its own link");
    }

    /// <summary>Gate F1 (ii): the same row with the S link removed is refused by the same check.</summary>
    [Fact]
    public async Task ACopyPlacedInTheCanonicalsSecureContainer_WithItsSecureRecordLinkRemoved_FailsThePointerCheck()
    {
        var (_, copy) = await SaveACopyPlacedInTheCanonicalsSecureContainerAsync();
        (await PointerAllowedAsync(copy.Id, copy.DriveId, copy.ItemId)).Should().BeTrue("the control: allowed with the link");

        copy.OtherFilingLinks.Remove("sprk_relatedproject");

        (await PointerAllowedAsync(copy.Id, copy.DriveId, copy.ItemId)).Should().BeFalse(
            "without the S link nothing on the row ties it to the secure container (the canonical link is not followed)");
    }

    /// <summary>
    /// Gate F1 (iii): a row that keeps its related S link but whose pointer a user re-wrote (another item in S's container, or
    /// another drive) is refused: the field-secured columns (<c>sprk_graphitemidbound</c>, <c>sprk_graphdriveid</c>), not the
    /// link, carry the trust.
    /// </summary>
    [Theory]
    [InlineData("another item in the secure container")]
    [InlineData("another drive")]
    public async Task ACopyWithItsSecureRecordLink_WhosePointerIsReWritten_FailsThePointerCheck(string repoint)
    {
        var (world, copy) = await SaveACopyPlacedInTheCanonicalsSecureContainerAsync();
        var (drive, item) = repoint == "another item in the secure container"
            ? (CanonicalDrive, world.Documents.Values.Single(r => r.Id != copy.Id).ItemId!)
            : (PickContainer, world.SeedDocument(PickContainer, "Other.txt", Encoding.UTF8.GetBytes("Other content (gate F1).")).ItemId);
        copy.DriveId = drive;
        copy.ItemId = item;

        copy.OtherFilingLinks.Should().ContainKey("sprk_relatedproject", "the S link is intact");
        (await PointerAllowedAsync(copy.Id, drive, item)).Should().BeFalse(
            "the item differs from the row's field-secured copy of its item id");
    }

    /// <summary>Gate F1 must-not-fire: a copy of a canonical that is not secure gets no related link.</summary>
    [Fact]
    public async Task ACopyOfANonSecureCanonical_GetsNoRelatedLink()
    {
        var world = NewWorld(realHash: true, claimed: true);
        world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);

        var response = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var created = world.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.ContainerId.Should().Be(PickContainer);
        created.RelatedFiling.Should().BeNull("not placed in a secure container: nothing to link");
    }

    /// <summary>
    /// Gate F1: the secure record that claims the canonical's container is of a table with no related document column the create
    /// can write (an agreement: <c>sprk_relatedagreement</c> exists, but a create's related filing cannot carry it). OFFICE_014,
    /// not retryable, naming nothing, before any write.
    /// </summary>
    [Fact]
    public async Task ACanonicalInTheContainerOfASecureRecordWithNoRelatedColumn_IsRefusedOffice014_NothingWritten()
    {
        var world = NewWorld(realHash: true, claimed: false);
        world.SecureRecords[("sprk_agreement", SecureAgreement)] = CanonicalDrive;
        var (canonicalId, _) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        world.Documents[canonicalId].OtherFilingLinks["sprk_relatedagreement"] =
            new Microsoft.Xrm.Sdk.EntityReference("sprk_agreement", SecureAgreement);
        SecureWhenTheCanonicalIsAParent(canonicalId);
        (await PointerAllowedAsync(canonicalId, CanonicalDrive, world.Documents[canonicalId].ItemId))
            .Should().BeTrue("the control: the canonical's own pointer verifies, so the refusal is the link's");

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        await ShouldBePlacementRefusalAsync(world, refused, canonicalId);
        (await refused.Content.ReadAsStringAsync()).Should().NotContain(SecureAgreement.ToString());
    }

    // ── Gate pass 2 (F1): the link to S is written app-only, so the caller must hold Read AND AppendTo on S ───────────────────

    /// <summary>
    /// Gate pass 2 (F1) must-fire: a caller who may read the canonical but holds only Read on S (a View Only member of S) may not
    /// add a document to S's related documents. OFFICE_014, not retryable, naming nothing, before any write (no job row).
    /// </summary>
    [Fact]
    public async Task ASecureRecordTheCallerMayReadButNotAppendTo_IsRefusedOffice014_NotRetryable_NothingWritten()
    {
        var world = NewWorld(realHash: true, claimed: true);
        var (canonicalId, _) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        SecureWhenTheCanonicalIsAParent(canonicalId);
        world.EmailFiling.SetCallerRights(SecureProject, AccessRights.Read); // View Only on S
        var asked = new ConcurrentQueue<Guid>();
        world.EmailFiling.OnCallerRightsRead = asked.Enqueue;

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        await ShouldBePlacementRefusalAsync(world, refused, canonicalId);
        asked.Should().Contain(SecureProject, "the caller's rights on S were asked");
    }

    /// <summary>Gate pass 2 (F1) must-fire: the caller's rights on S cannot be read → the retryable undecided refusal, nothing written.</summary>
    [Fact]
    public async Task ASecureRecordWhoseCallerRightsCannotBeRead_IsRefusedRetryable_NamingNothing_NothingWritten()
    {
        var world = NewWorld(realHash: true, claimed: true);
        var (canonicalId, _) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        SecureWhenTheCanonicalIsAParent(canonicalId);
        world.EmailFiling.SetCallerRights(SecureProject, null); // no answer: an OBO or transport fault

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        await ShouldBeUndecidedRefusalAsync(refused, canonicalId);
        (await refused.Content.ReadAsStringAsync()).Should().NotContain(SecureProject.ToString());
        ShouldHaveWrittenNothing(world);
    }

    /// <summary>Gate pass 2 (F1) must-not-fire: Read AND AppendTo on S → placed in S's container and linked to S, as before.</summary>
    [Fact]
    public async Task ASecureRecordTheCallerMayReadAndAppendTo_TheCopyIsPlacedAndLinkedAsBefore()
    {
        var world = NewWorld(realHash: true, claimed: true);
        var (canonicalId, _) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        SecureWhenTheCanonicalIsAParent(canonicalId);
        world.EmailFiling.SetCallerRights(SecureProject, AccessRights.Read | AccessRights.AppendTo);
        var asked = new ConcurrentQueue<Guid>();
        world.EmailFiling.OnCallerRightsRead = asked.Enqueue;

        var response = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        asked.Should().Contain(SecureProject, "the caller's rights on S were asked");
        var created = world.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.ContainerId.Should().Be(CanonicalDrive);
        created.RelatedFiling.Should().ContainSingle().Which.Should().Be(new DocumentAssociationBind(
            DocumentLinkFields.All.Single(f => f.LogicalName == "sprk_relatedproject"), SecureProject));
    }

    // ── Must fire: the canonical's container cannot be verified → OFFICE_014, not retryable, nothing written ──────────────────

    [Fact]
    public async Task ASecureCanonical_WithNoDrive_IsRefusedOffice014_NothingWritten()
    {
        var world = NewWorld(realHash: true, claimed: true);
        var (canonicalId, _) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content, withPointers: false);
        SecureWhenTheCanonicalIsAParent(canonicalId);

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        await ShouldBePlacementRefusalAsync(world, refused, canonicalId);
    }

    [Fact]
    public async Task ASecureCanonical_WhoseDriveNoSecureRecordClaims_IsRefusedOffice014_NothingWritten()
    {
        var world = NewWorld(realHash: true, claimed: false);
        var (canonicalId, _) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        SecureWhenTheCanonicalIsAParent(canonicalId);

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        await ShouldBePlacementRefusalAsync(world, refused, canonicalId);
    }

    /// <summary>
    /// Fix round 1 (item 1): the canonical row's drive is used only when its pointer verifies (the version save's round-72 check):
    /// the item was uploaded by the row's creator, and the row belongs to the secure record that claims the drive.
    /// </summary>
    [Theory]
    [InlineData("the item was uploaded by someone else")]
    [InlineData("the row does not belong to the secure record")]
    public async Task ASecureCanonical_WhosePointerDoesNotVerify_IsRefusedOffice014_NothingWritten(string why)
    {
        var world = NewWorld(realHash: true, claimed: true);
        var (canonicalId, canonicalItemId) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        if (why == "the item was uploaded by someone else")
        {
            world.UnverifiedPointerItems.Add(canonicalItemId);
        }
        else
        {
            world.SecureContainerRowsBelongToTheirRecord = false;
        }

        SecureWhenTheCanonicalIsAParent(canonicalId);

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        await ShouldBePlacementRefusalAsync(world, refused, canonicalId);
    }

    /// <summary>
    /// The comparison the post-upload guard makes between the canonical's verified secure container and the upload's drive
    /// (fix round 1, item 10b: <see cref="Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.IsSameContainerId"/>, the
    /// resolver's own, replacing a local copy): trimmed and exact; a blank or missing container never matches. (A copy with a
    /// communication C as well is refused outright, item 10c: not reachable through the route, so it has no route test.)
    /// </summary>
    [Theory]
    [InlineData("b!other-secure", "b!canonical-secure", false)]
    [InlineData("", "b!canonical-secure", false)]
    [InlineData(null, "b!canonical-secure", false)]
    [InlineData("b!canonical-secure", "", false)]
    [InlineData(" b!same ", "b!same", true)]
    public void TheCanonicalsContainerAndTheUploadsDrive_AreComparedTrimmedAndExact(string? canonicalContainer, string uploadDrive, bool same)
    {
        Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.IsSameContainerId(canonicalContainer, uploadDrive).Should().Be(same);
    }

    // ── Must fire: a caller who may not read the canonical gets an independent document that reveals nothing ─────────────────

    [Fact]
    public async Task ASecureCanonical_TheCallerMayNotReadIt_IsAnIndependentDocument_Unlinked_InThePicksContainer_OrdinaryOwner_SameAnswerAsANonCopy()
    {
        var world = NewWorld(realHash: true, claimed: true);
        var (canonicalId, _) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        world.EmailFiling.SetCallerRights(canonicalId, AccessRights.Write | AccessRights.AppendTo);
        SecureWhenTheCanonicalIsAParent(canonicalId);

        var copyResponse = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));
        var copyText = await copyResponse.Content.ReadAsStringAsync();

        copyResponse.StatusCode.Should().Be(HttpStatusCode.Accepted, copyText);
        var created = world.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.ContainerId.Should().Be(PickContainer);
        created.OwningTeamId.Should().Be(RecordOwnershipResolverDouble.DefaultTeamId);
        world.Documents.Values.Single(r => r.Id != canonicalId).CanonicalDocumentId.Should().BeNull("never linked");
        Fixture.Ownership.Requests.Should().NotContain(c => c.SecureOnlyParents.Any(p => p.RecordId == canonicalId),
            "the owner is never asked with a canonical the caller may not read");
        copyText.Should().NotContain(canonicalId.ToString()).And.NotContain(CanonicalDrive);

        var nonCopyResponse = await PostAsync(
            OfficeVersionSaveWorld.NewDocumentSave("Other.txt", Encoding.UTF8.GetBytes("Unrelated notes (task 162).")));
        var nonCopyText = await nonCopyResponse.Content.ReadAsStringAsync();
        nonCopyResponse.StatusCode.Should().Be(copyResponse.StatusCode, nonCopyText);
        WithoutJobIdentity(copyText).Should().Be(WithoutJobIdentity(nonCopyText), "the answer is a non-copy's answer");
    }

    // ── Must fire: an undecided rights answer on a SECURE canonical refuses, retryable, before any write ──────────────────────

    [Fact]
    public async Task ASecureCanonical_TheCallersRightsCannotBeRead_IsRefusedRetryable_NamingNothing_NothingWritten()
    {
        var world = NewWorld(realHash: true, claimed: true);
        var (canonicalId, _) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        world.EmailFiling.SetCallerRights(canonicalId, null); // no answer: an OBO or transport fault
        SecureWhenTheCanonicalIsAParent(canonicalId);

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        var text = await refused.Content.ReadAsStringAsync();
        refused.IsSuccessStatusCode.Should().BeFalse(text);
        var body = JsonNode.Parse(text)!;
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014");
        body["retryable"]!.GetValue<bool>().Should().BeTrue("M5's undecided refusal: a retry may succeed");
        text.Should().NotContainEquivalentOf("secure");
        text.Should().NotContain(canonicalId.ToString()).And.NotContain(CanonicalDrive);
        ShouldHaveWrittenNothing(world);
    }

    // ── Fix round 1 (item 12, uac-r2 K2): undecided rights split by the canonical's secure status, before the upload ─────────────

    [Fact]
    public async Task ANonSecureCanonical_TheCallersRightsCannotBeRead_IsSavedUnlinked_InThePicksContainer_TodaysOwner_Logged()
    {
        var world = NewWorld(realHash: true, claimed: true);
        var (canonicalId, _) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        world.EmailFiling.SetCallerRights(canonicalId, null); // no answer: an OBO or transport fault

        var response = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, text);
        var created = world.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.ContainerId.Should().Be(PickContainer, "the container it would otherwise get");
        created.OwningTeamId.Should().Be(RecordOwnershipResolverDouble.DefaultTeamId);
        world.Documents.Values.Single(r => r.Id != canonicalId).CanonicalDocumentId.Should().BeNull("an independent document");
        text.Should().NotContain(canonicalId.ToString()).And.NotContain(CanonicalDrive);
        ShouldHaveLoggedUnlinked(text);
        world.DeletedItemIds.Should().BeEmpty();
    }

    [Theory]
    [InlineData("the owner question is refused")]
    [InlineData("the owner question faults")]
    public async Task ACanonicalWhoseSecureStatusCannotBeDecided_TheCallersRightsCannotBeRead_IsRefusedRetryable_NothingWritten(string why)
    {
        var world = NewWorld(realHash: true, claimed: true);
        var (canonicalId, _) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        world.EmailFiling.SetCallerRights(canonicalId, null);
        SecureStatusUndecidedWhenTheCanonicalIsAParent(canonicalId, why);

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        await ShouldBeUndecidedRefusalAsync(refused, canonicalId);
        ShouldHaveWrittenNothing(world);
    }

    // ── Must fire (fix round 1, item 11, uac-r2 K1): no target record and no caller token exchange → refused, match or not ────

    [Fact]
    public async Task NoTargetRecord_TheCallersTokenCannotBeExchanged_IsRefusedRetryable_BeforeTheLookup_TheSameAnswerMatchOrNot()
    {
        var world = NewWorld(realHash: true, claimed: true);
        var (canonicalId, _) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        SecureWhenTheCanonicalIsAParent(canonicalId);
        world.EmailFiling.CallerTokenExchangeFails = true;

        var noMatch = await PostAsync(WithNoTarget(
            OfficeVersionSaveWorld.NewDocumentSave("Other.txt", Encoding.UTF8.GetBytes("Unrelated notes (task 162 K1)."))));
        var match = await PostAsync(WithNoTarget(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content)));

        var noMatchText = await noMatch.Content.ReadAsStringAsync();
        var matchText = await match.Content.ReadAsStringAsync();
        await ShouldBeUndecidedRefusalAsync(noMatch, canonicalId);
        await ShouldBeUndecidedRefusalAsync(match, canonicalId);
        match.StatusCode.Should().Be(noMatch.StatusCode);
        RefusalShape(matchText).Should().Be(RefusalShape(noMatchText), "a match and a non-match get the same answer");
        world.CanonicalHashQueries.Should().BeEmpty("refused before the hash lookup, every time");
        ShouldHaveWrittenNothing(world);
    }

    [Fact]
    public async Task NoTargetRecord_AStampedWordCreate_RunsNoExchangeCheck_SavesAsToday()
    {
        // Must not fire: a stamped create cannot be a copy, so it is unchanged even when the exchange would fail.
        var world = NewWorld(realHash: true, claimed: true);
        world.EmailFiling.CallerTokenExchangeFails = true;

        var response = await PostAsync(WithNoTarget(
            OfficeVersionSaveWorld.NewDocumentSave("Brief.docx", MinimalDocx.Create("Task 162 K1 stamped create"))));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        world.CreatedDocumentRequests.Should().ContainSingle();
    }

    // ── Must fire (fix round 1, item 4): a failed lookup before the upload is undecided, never "no canonical" ───────────────────

    [Fact]
    public async Task TheCanonicalLookupBeforeTheUploadFails_IsRefusedRetryable_NamingNothing_NothingWritten()
    {
        var world = NewWorld(realHash: true, claimed: true);
        var (canonicalId, _) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        SecureWhenTheCanonicalIsAParent(canonicalId);
        world.FailCanonicalHashLookups = true;

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        var text = await refused.Content.ReadAsStringAsync();
        refused.IsSuccessStatusCode.Should().BeFalse(text);
        var body = JsonNode.Parse(text)!;
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014");
        body["retryable"]!.GetValue<bool>().Should().BeTrue("undecided: a retry may succeed");
        text.Should().NotContain(canonicalId.ToString()).And.NotContain(CanonicalDrive);
        world.CanonicalHashQueries.Should().ContainSingle("refused at the lookup before the upload");
        ShouldHaveWrittenNothing(world);
    }

    [Fact]
    public async Task AStampedWordCreate_WhenTheCanonicalLookupFails_SavesAsToday()
    {
        // Must not fire: a stamped create runs no lookup before the upload, and the identity read after it treats a failed lookup
        // as today (no canonical, the hash still stamped).
        var world = NewWorld(realHash: true, claimed: true);
        world.FailCanonicalHashLookups = true;

        var response = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave("Brief.docx", MinimalDocx.Create("Task 162 item 4")));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        world.CreatedDocumentRequests.Should().ContainSingle().Which.ContainerId.Should().Be(PickContainer);
        world.CanonicalHashQueries.Should().ContainSingle("only the identity read after the upload");
    }

    // ── Must fire: the post-upload read never links to a canonical the caller may not read ───────────────────────────────────

    [Fact]
    public async Task NoCanonicalBeforeTheUpload_ASecureOneAfterIt_TheCallerMayNotReadIt_IsNotLinked_OrdinaryOwner()
    {
        var world = NewWorld(realHash: false, claimed: false); // the stand-in hash: found only after the upload
        var (canonicalId, _) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        world.EmailFiling.SetCallerRights(canonicalId, AccessRights.None);
        SecureWhenTheCanonicalIsAParent(canonicalId);

        var response = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var created = world.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.OwningTeamId.Should().Be(RecordOwnershipResolverDouble.DefaultTeamId, "the owner asked before the upload");
        created.ContainerId.Should().Be(PickContainer);
        world.Documents.Values.Single(r => r.Id != canonicalId).CanonicalDocumentId.Should().BeNull("never linked");
        Fixture.Ownership.Requests.Should().NotContain(c => c.SecureOnlyParents.Any(p => p.RecordId == canonicalId));
        world.DeletedItemIds.Should().BeEmpty();
    }

    // ── Must fire (fix round 1, item 8): the caller's rights on a SECURE canonical found only after the upload cannot be read ──
    // (The non-secure and secure-status-undecided branches of this case follow uac-r2's K2 split, fix round 1 item 12.)

    [Fact]
    public async Task NoCanonicalBeforeTheUpload_ASecureOneAfterIt_TheCallersRightsCannotBeRead_IsRefusedRetryable_NoRow_OwnUploadRemoved()
    {
        var world = NewWorld(realHash: false, claimed: false); // the stand-in hash: found only after the upload
        var (canonicalId, canonicalItemId) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        world.EmailFiling.SetCallerRights(canonicalId, null); // no answer: an OBO or transport fault
        SecureWhenTheCanonicalIsAParent(canonicalId);

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        var text = await refused.Content.ReadAsStringAsync();
        refused.IsSuccessStatusCode.Should().BeFalse(text);
        var body = JsonNode.Parse(text)!;
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014");
        body["retryable"]!.GetValue<bool>().Should().BeTrue("undecided: a retry may succeed");
        text.Should().NotContainEquivalentOf("secure");
        text.Should().NotContain(canonicalId.ToString()).And.NotContain(CanonicalDrive);
        world.DocumentCreates.Should().Be(0, "no document row");
        world.FinalizationPayloads.Should().BeEmpty();
        var upload = world.UploadedItems.Should().ContainSingle().Subject;
        world.DeletedItemIds.Should().Equal(new[] { upload.ItemId }, "only this request's own upload is removed");
        world.SpeItems.Should().ContainKey(canonicalItemId, "the canonical's file is untouched");
    }

    // ── Fix round 1 (items 8 and 12, uac-r2 K2): the same split after the upload ──────────────────────────────────────────────────

    [Fact]
    public async Task NoCanonicalBeforeTheUpload_ANonSecureOneAfterIt_TheCallersRightsCannotBeRead_IsSavedUnlinked_InThePicksContainer_Logged()
    {
        var world = NewWorld(realHash: false, claimed: false); // the stand-in hash: found only after the upload
        var (canonicalId, _) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        world.EmailFiling.SetCallerRights(canonicalId, null);

        var response = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, text);
        var created = world.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.ContainerId.Should().Be(PickContainer);
        created.OwningTeamId.Should().Be(RecordOwnershipResolverDouble.DefaultTeamId, "the owner asked before the upload");
        world.Documents.Values.Single(r => r.Id != canonicalId).CanonicalDocumentId.Should().BeNull("never linked");
        ShouldHaveLoggedUnlinked(text);
        world.DeletedItemIds.Should().BeEmpty("the upload is the document's own file");
    }

    [Theory]
    [InlineData("the owner question is refused")]
    [InlineData("the owner question faults")]
    public async Task NoCanonicalBeforeTheUpload_OneAfterIt_WhoseSecureStatusCannotBeDecided_TheCallersRightsCannotBeRead_IsRefusedRetryable_OwnUploadRemoved(string why)
    {
        var world = NewWorld(realHash: false, claimed: false);
        var (canonicalId, canonicalItemId) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        world.EmailFiling.SetCallerRights(canonicalId, null);
        SecureStatusUndecidedWhenTheCanonicalIsAParent(canonicalId, why);

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        await ShouldBeUndecidedRefusalAsync(refused, canonicalId);
        world.DocumentCreates.Should().Be(0, "no document row");
        world.FinalizationPayloads.Should().BeEmpty();
        var upload = world.UploadedItems.Should().ContainSingle().Subject;
        world.PermanentlyDeletedItems.Should().Equal(new[] { upload }, "only this request's own upload is removed");
        world.SpeItems.Should().ContainKey(canonicalItemId, "the canonical's file is untouched");
    }

    // ── Must fire (fix round 1, C-2): a decision read after the upload that is cancelled is undecided: the upload is removed ───

    [Fact]
    public async Task TheRequestIsAbortedDuringTheRightsReadAfterTheUpload_TheOwnUploadIsRemoved_NotLeftUnalerted()
    {
        var world = NewWorld(realHash: false, claimed: false); // the stand-in hash: the canonical is found only after the upload
        var (canonicalId, canonicalItemId) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        SecureWhenTheCanonicalIsAParent(canonicalId);
        // The caller disconnects while the caller's rights on the canonical are read; the probe double rethrows the cancellation as
        // the real probe does.
        world.EmailFiling.OnCallerRightsRead = recordId =>
        {
            if (recordId == canonicalId)
                Fixture.AbortTheCurrentRequest();
        };

        // A disconnected caller reads no answer, so the answer is not asserted; only what happened to the upload is.
        await Record.ExceptionAsync(() => PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content)));

        var upload = world.UploadedItems.Should().ContainSingle().Subject;
        world.PermanentlyDeletedItems.Should().Equal(new[] { upload }, "the own upload is removed, for good");
        world.SpeItems.Should().NotContainKey(upload.ItemId);
        world.SpeItems.Should().ContainKey(canonicalItemId, "the canonical's file is untouched");
        world.DocumentCreates.Should().Be(0, "no document row");
        Fixture.Logs.Should().ContainSingle(l => l.Message.StartsWith("office_copy_decision_undecided"));
        Fixture.Logs.Should().ContainSingle(l => l.Message.StartsWith("office_copy_upload_permanently_deleted"));
        Fixture.Logs.Should().NotContain(l => l.Message.StartsWith("office_copy_upload_not_removed"));
    }

    // ── Must fire: a secure canonical found only after the upload, not in its secure container → own upload removed, OFFICE_014 ─

    [Fact]
    public async Task NoCanonicalBeforeTheUpload_ASecureOneAfterIt_TheCallerMayReadIt_OwnUploadPermanentlyDeleted_RefusedOffice014_NoRow_Logged()
    {
        var world = NewWorld(realHash: false, claimed: false);
        var (canonicalId, canonicalItemId) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        SecureWhenTheCanonicalIsAParent(canonicalId);

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        await ShouldBeRefusedAfterTheUploadAsync(world, refused, canonicalId, canonicalItemId);
        var upload = world.UploadedItems.Should().ContainSingle().Subject;
        world.PermanentlyDeletedItems.Should().Equal(new[] { upload }, "only this request's own upload, for good");
        world.PermanentDeleteIfMatches.Should().Equal(world.UploadedETags, "conditional on the eTag the upload returned (K3)");
        world.RecycledItemIds.Should().BeEmpty("the permanent delete succeeded: nothing goes to the recycle bin");
        world.SpeItems.Values.Should().NotContain(i => i.Name == CopyFileName, "the upload is gone");
        var logged = Fixture.Logs.Should().ContainSingle(l => l.Message.StartsWith("office_copy_upload_permanently_deleted")).Subject;
        logged.Message.Should().Contain(upload.DriveId).And.Contain(upload.ItemId).And.NotContain(CopyFileName, "ids and a code only");
        Fixture.Logs.Should().NotContain(l => l.Message.StartsWith("office_copy_upload_in_recycle_bin"));
    }

    // ── Must fire (fix round 1, item 5): the canonical accepted before the upload is placement-checked after it too ────────────

    [Fact]
    public async Task TheSameCanonicalBeforeAndAfterTheUpload_WhoseOwnerBecameSecure_OutsideItsSecureContainer_IsRefused_OwnUploadRemoved()
    {
        // The owner asked before the upload (with the canonical) is not secure, so the copy goes to the pick's container; asked again
        // after the upload it is secure. The same canonical is found both times; the copy is still not in a secure container.
        var world = NewWorld(realHash: true, claimed: true);
        var (canonicalId, canonicalItemId) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        var asksWithTheCanonical = 0;
        Fixture.Ownership.AnswerFor = context =>
            context.SecureOnlyParents.Any(p => p.RecordId == canonicalId) && Interlocked.Increment(ref asksWithTheCanonical) > 1
                ? RecordOwnerResolution.Owned(SecureTeam) with { IsSecureOwner = true }
                : null;

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        await ShouldBeRefusedAfterTheUploadAsync(world, refused, canonicalId, canonicalItemId);
        asksWithTheCanonical.Should().Be(2, "asked before the upload and after it, both times with the canonical");
        var upload = world.UploadedItems.Should().ContainSingle().Subject;
        upload.DriveId.Should().Be(PickContainer, "placed for the owner asked before the upload");
        world.DeletedItemIds.Should().Equal(new[] { upload.ItemId }, "only this request's own upload is removed");
    }

    // ── Must fire: the permanent delete fails → the recycle-bin delete, with the alert ────────────────────────────────────────

    [Fact]
    public async Task ThePermanentDeleteFails_TheOwnUploadGoesToTheRecycleBin_AndTheAlertIsLogged()
    {
        var world = NewWorld(realHash: false, claimed: false);
        var (canonicalId, canonicalItemId) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        SecureWhenTheCanonicalIsAParent(canonicalId);
        world.FailPermanentDeletes = true;

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        await ShouldBeRefusedAfterTheUploadAsync(world, refused, canonicalId, canonicalItemId);
        var upload = world.UploadedItems.Should().ContainSingle().Subject;
        world.PermanentlyDeletedItems.Should().BeEmpty();
        world.RecycledItemIds.Should().Equal(new[] { upload.ItemId }, "the fallback removes only this request's own upload");
        var alert = Fixture.Logs.Should().ContainSingle(l => l.Message.StartsWith("office_copy_upload_in_recycle_bin")).Subject;
        alert.Level.Should().Be(LogLevel.Error);
        alert.Message.Should().Contain(upload.DriveId).And.Contain(upload.ItemId).And.NotContain(CopyFileName, "ids and a code only");
        Fixture.Logs.Should().NotContain(l => l.Message.StartsWith("office_copy_upload_permanently_deleted"));
        Fixture.Logs.Should().NotContain(l => l.Message.StartsWith("office_copy_upload_not_removed"));
    }

    // ── Must fire (fix round 1, item 2): both deletes fail → not removed, alerted as such, never reported as recycled ──────────

    [Fact]
    public async Task ThePermanentAndTheRecycleBinDeletesBothFail_TheUploadIsNotRemoved_AlertedAsSuch_NoRecycleBinAlert()
    {
        var world = NewWorld(realHash: false, claimed: false);
        var (canonicalId, canonicalItemId) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        SecureWhenTheCanonicalIsAParent(canonicalId);
        world.FailPermanentDeletes = true;
        world.FailRecycleDeletes = true;

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        await ShouldBeRefusedAfterTheUploadAsync(world, refused, canonicalId, canonicalItemId);
        var upload = world.UploadedItems.Should().ContainSingle().Subject;
        world.DeletedItemIds.Should().BeEmpty();
        world.SpeItems.Should().ContainKey(upload.ItemId, "neither delete removed it");
        ShouldHaveAlertedNotRemoved(upload);
        Fixture.Logs.Should().NotContain(l => l.Message.StartsWith("office_copy_upload_in_recycle_bin"),
            "the recycle-bin delete was not confirmed");
        Fixture.Logs.Should().NotContain(l => l.Message.StartsWith("office_copy_upload_permanently_deleted"));
    }

    // ── Must fire (gate pass 1, F4): an item the upload reclaimed (it existed before) is never permanently deleted ──────────────

    [Fact]
    public async Task AReclaimedItem_IsNeverPermanentlyDeleted_ItGoesToTheRecycleBin_WithItsOwnAlertReason()
    {
        var world = NewWorld(realHash: false, claimed: false);
        var (canonicalId, canonicalItemId) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        SecureWhenTheCanonicalIsAParent(canonicalId);
        // An orphan under the copy's name in the pick's container (an earlier attempt uploaded, then failed before its row): the
        // save's Fail upload collides, nothing owns the name, so the save reclaims the item (Replace). It keeps its id and history.
        var orphan = new OfficeVersionSaveWorld.SpeItem { DriveId = PickContainer, Id = $"item-{Guid.NewGuid():N}", Name = CopyFileName };
        orphan.Versions.Add(Encoding.UTF8.GetBytes("An earlier attempt's bytes (task 162 F4)."));
        world.SpeItems[orphan.Id] = orphan;

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        await ShouldBeRefusedAfterTheUploadAsync(world, refused, canonicalId, canonicalItemId);
        world.UploadedItems.Should().Equal(new[] { (PickContainer, orphan.Id) }, "the save's upload is the reclaimed orphan");
        world.PermanentlyDeletedItems.Should().BeEmpty("the item existed before this request: its history is never destroyed");
        world.PermanentDeleteIfMatches.Should().BeEmpty("no permanent delete is even sent");
        world.RecycledItemIds.Should().Equal(new[] { orphan.Id }, "taken out of the container, recoverably");
        var alert = Fixture.Logs.Should().ContainSingle(l => l.Message.StartsWith("office_copy_upload_in_recycle_bin")).Subject;
        alert.Level.Should().Be(LogLevel.Error);
        alert.Message.Should().Contain(orphan.Id).And.Contain("reclaimed_item_not_permanently_deleted")
            .And.NotContain(CopyFileName, "ids and a code only");
        Fixture.Logs.Should().NotContain(l => l.Message.StartsWith("office_copy_upload_permanently_deleted"));
        Fixture.Logs.Should().NotContain(l => l.Message.StartsWith("office_copy_upload_not_removed"));
    }

    // ── Must fire (gate F1 round, K4): a 412 whose item still holds this upload's content is retried ONCE with its current eTag ─

    [Fact]
    public async Task TheItemsETagMovesAfterTheReChecks_ItsContentIsUnchanged_ThePermanentDeleteIsRetriedOnceWithTheCurrentETag_Deleted()
    {
        var world = NewWorld(realHash: false, claimed: false);
        var (canonicalId, canonicalItemId) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        SecureWhenTheCanonicalIsAParent(canonicalId);
        // A change that is not content (its hash still matches, so the D1 re-check passes) moves the item's eTag before the delete.
        world.OnUploadReferenceRecheck = itemId => world.SpeItems[itemId].MetadataRevisions++;

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        await ShouldBeRefusedAfterTheUploadAsync(world, refused, canonicalId, canonicalItemId);
        var upload = world.UploadedItems.Should().ContainSingle().Subject;
        world.PermanentDeleteIfMatches.Should().HaveCount(2, "the first delete and ONE retry");
        world.PermanentDeleteIfMatches[0].Should().Be(world.UploadedETags.Single(), "first with the upload's own eTag (K3)");
        world.PermanentDeleteIfMatches[1].Should().NotBe(world.UploadedETags.Single(), "the retry carries the item's current eTag");
        world.PermanentlyDeletedItems.Should().Equal(new[] { upload }, "the content is still this upload's (D1): deleted for good");
        world.RecycledItemIds.Should().BeEmpty();
        world.SpeItems.Should().NotContainKey(upload.ItemId);
        Fixture.Logs.Should().ContainSingle(l => l.Message.StartsWith("office_copy_upload_permanently_deleted"));
        Fixture.Logs.Should().NotContain(l => l.Message.StartsWith("office_copy_upload_not_removed"));
        Fixture.Logs.Should().NotContain(l => l.Message.StartsWith("office_copy_upload_in_recycle_bin"));
    }

    // ── Must fire (gate pass 1, K3; gate F1 round, K4): the item's content changes too → nothing deleted, no fallback ──────────

    [Fact]
    public async Task TheItemsETagMovesAndItsContentChanges_NothingIsDeleted_NoRetry_NoRecycleBinFallback()
    {
        var world = NewWorld(realHash: false, claimed: false);
        var (canonicalId, canonicalItemId) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        SecureWhenTheCanonicalIsAParent(canonicalId);
        // The eTag moves after the re-checks (so the first delete answers 412), and by the time the item is re-read someone has
        // written new content to it: it no longer holds this upload.
        world.OnUploadReferenceRecheck = itemId => world.SpeItems[itemId].MetadataRevisions++;
        world.OnPermanentDeletePreconditionFailed = itemId =>
            world.SpeItems[itemId].Versions.Add(Encoding.UTF8.GetBytes("Someone else's edit (task 162 K4)."));

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        await ShouldBeRefusedAfterTheUploadAsync(world, refused, canonicalId, canonicalItemId);
        var upload = world.UploadedItems.Should().ContainSingle().Subject;
        world.PermanentDeleteIfMatches.Should().Equal(world.UploadedETags, "only the first delete: the content changed, so no retry");
        world.PermanentlyDeletedItems.Should().BeEmpty("412, and the item no longer holds this upload's content");
        world.RecycledItemIds.Should().BeEmpty("no fallback: the item is no longer provably the own upload");
        world.SpeItems.Should().ContainKey(upload.ItemId);
        ShouldHaveAlertedNotRemoved(upload);
        Fixture.Logs.Should().ContainSingle(l => l.Message.StartsWith("office_copy_upload_not_removed"))
            .Which.Message.Should().Contain("item_changed_since_upload");
        Fixture.Logs.Should().NotContain(l => l.Message.StartsWith("office_copy_upload_in_recycle_bin"));
        Fixture.Logs.Should().NotContain(l => l.Message.StartsWith("office_copy_upload_permanently_deleted"));
    }

    // ── Must fire (fix round 1, item 2): a request aborted after the upload still removes its own upload ─────────────────────

    [Fact]
    public async Task TheRequestIsAbortedAfterTheUpload_TheRemovalOfTheOwnUploadStillRuns()
    {
        var world = NewWorld(realHash: false, claimed: false);
        var (canonicalId, _) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        SecureWhenTheCanonicalIsAParent(canonicalId);
        // The caller disconnects as the removal starts (its first read); the doubles honour a cancelled token, as Dataverse and
        // Graph do.
        world.OnUploadReferenceRecheck = _ => Fixture.AbortTheCurrentRequest();

        // A disconnected caller reads no answer, so the answer is not asserted; only what happened to the upload is.
        await Record.ExceptionAsync(() => PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content)));

        var upload = world.UploadedItems.Should().ContainSingle().Subject;
        world.PermanentlyDeletedItems.Should().Equal(new[] { upload }, "the removal does not run on the request's token");
        world.SpeItems.Should().NotContainKey(upload.ItemId);
        Fixture.Logs.Should().ContainSingle(l => l.Message.StartsWith("office_copy_upload_permanently_deleted"));
        Fixture.Logs.Should().NotContain(l => l.Message.StartsWith("office_copy_upload_not_removed"));
    }

    // ── Must fire (fix round 1, item 6, decision D1): an item that no longer holds this request's upload is never deleted ─────

    [Theory]
    [InlineData("the item was reclaimed: its content changed after the upload")]
    [InlineData("the item's hash cannot be read")]
    public async Task TheItemNoLongerProvablyHoldsTheOwnUpload_NothingIsDeleted_AndItIsAlerted(string why)
    {
        var world = NewWorld(realHash: false, claimed: false);
        var (canonicalId, canonicalItemId) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        SecureWhenTheCanonicalIsAParent(canonicalId);
        // Between the identity read after the upload (the baseline: SPE's own hash then) and the delete.
        world.OnUploadReferenceRecheck = itemId =>
        {
            if (why.StartsWith("the item was reclaimed"))
                world.SpeItems[itemId].Versions.Add(Encoding.UTF8.GetBytes("Someone else's content now (task 162 item 6)."));
            else
                world.SpeItems.Remove(itemId); // the world's hash read answers null for an item it does not hold
        };

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        await ShouldBeRefusedAfterTheUploadAsync(world, refused, canonicalId, canonicalItemId);
        var upload = world.UploadedItems.Should().ContainSingle().Subject;
        world.DeletedItemIds.Should().BeEmpty(why);
        world.PermanentlyDeletedItems.Should().BeEmpty(why);
        world.RecycledItemIds.Should().BeEmpty("no fallback either: nothing is deleted");
        ShouldHaveAlertedNotRemoved(upload);
        Fixture.Logs.Should().NotContain(l => l.Message.StartsWith("office_copy_upload_in_recycle_bin"));
    }

    // ── Must fire: a referenced upload, or one whose references cannot be read, is never deleted at all ──────────────────────

    /// <remarks>Fix round 1 (item 7): a row per <c>sprk_document</c> column that holds a drive item id
    /// (<see cref="OfficeDocumentPersistence.DocumentItemReferenceColumns"/>); a document naming the upload in any ONE of them
    /// keeps it, so the read ORs them.</remarks>
    [Theory]
    [InlineData("an attachment row references it")]
    [InlineData("the attachment read fails")]
    [InlineData("the document read fails")]
    [InlineData("a document names it in sprk_graphitemid")]
    [InlineData("a document names it in sprk_graphitemidbound")]
    [InlineData("a document names it in sprk_driveitemid")]
    [InlineData("a document names it in spk_fileviewerid")]
    [InlineData("a document names it in sprk_parentgraphitemid")]
    public async Task AnUploadThatIsReferenced_OrWhoseReferencesCannotBeRead_IsNeverDeleted(string why)
    {
        var world = NewWorld(realHash: false, claimed: false);
        var (canonicalId, canonicalItemId) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        SecureWhenTheCanonicalIsAParent(canonicalId);
        world.AttachmentRowsReferenceEveryItem = why == "an attachment row references it";
        world.FailAttachmentReferenceLookup = why == "the attachment read fails";
        world.FailDocumentReferenceLookup = why == "the document read fails";
        const string NamedIn = "a document names it in ";
        if (why.StartsWith(NamedIn))
            world.DocumentRowsReferenceEveryItemBy.Add(why[NamedIn.Length..]);

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        await ShouldBeRefusedAfterTheUploadAsync(world, refused, canonicalId, canonicalItemId);
        var upload = world.UploadedItems.Should().ContainSingle().Subject;
        world.DeletedItemIds.Should().BeEmpty(why);
        world.PermanentlyDeletedItems.Should().BeEmpty(why);
        world.SpeItems.Should().ContainKey(upload.ItemId, "the item is kept");
        if (why.Contains("attachment"))
        {
            world.AttachmentReferenceQueries.Should().Equal(new[] { upload.ItemId }, "attachment rows were asked about this item");
        }

        ShouldHaveAlertedNotRemoved(upload); // fix round 1 (item 2): an upload kept for this reason is still alerted
    }

    // ── Must fire: no request field can name the item that is deleted ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ARequestCarryingOtherIds_CannotNameTheDeletedItem_OnlyTheUploadsOwnIdsAreDeleted()
    {
        var world = NewWorld(realHash: false, claimed: false);
        var (canonicalId, canonicalItemId) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        SecureWhenTheCanonicalIsAParent(canonicalId);
        var save = OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content);
        save = save with
        {
            IdempotencyKey = canonicalItemId,
            Document = save.Document! with { Title = canonicalItemId, VersionComment = $"{CanonicalDrive}/{canonicalItemId}" },
        };

        var refused = await PostAsync(save);

        await ShouldBeRefusedAfterTheUploadAsync(world, refused, canonicalId, canonicalItemId);
        var upload = world.UploadedItems.Should().ContainSingle().Subject;
        world.PermanentlyDeletedItems.Should().Equal(new[] { upload }, "the deleted ids are the upload's own, whatever the request carries");
        world.DeletedItemIds.Should().Equal(new[] { upload.ItemId });
        world.SpeItems.Should().ContainKey(canonicalItemId, "the item the request named is untouched");
    }

    // ── Must fire (gate pass 1, K2-fix): canonical A accepted before the upload, a different canonical B found after it ───────

    [Fact]
    public async Task ACanonicalAcceptedBeforeTheUpload_ADifferentOneFoundAfterIt_IsRefusedRetryable_OwnUploadRemoved_NeverTakesTheSecondsOwner()
    {
        const string OtherDrive = "b!other-canonical-162";
        var world = NewWorld(realHash: false, claimed: true);
        // A carries the real hash (found before the upload); B the world's SPE stand-in hash (found after it).
        var (canonicalA, canonicalAItemId) = world.SeedDocument(
            CanonicalDrive, CanonicalFileName, Content, linkedHash: SpeQuickXorHash.Compute(Content));
        var (canonicalB, canonicalBItemId) = world.SeedDocument(OtherDrive, "Other original.txt", Content);
        var askedWithB = 0;
        Fixture.Ownership.AnswerFor = context =>
        {
            if (context.SecureOnlyParents.Any(p => p.RecordId == canonicalB))
                Interlocked.Increment(ref askedWithB);
            return context.SecureOnlyParents.Any(p => p.RecordId == canonicalA || p.RecordId == canonicalB)
                ? RecordOwnerResolution.Owned(SecureTeam) with { IsSecureOwner = true }
                : null;
        };

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        await ShouldBeUndecidedRefusalAsync(refused, canonicalA);
        (await refused.Content.ReadAsStringAsync()).Should().NotContain(canonicalB.ToString()).And.NotContain(OtherDrive);
        world.DocumentCreates.Should().Be(0, "no document row");
        world.FinalizationPayloads.Should().BeEmpty();
        var upload = world.UploadedItems.Should().ContainSingle().Subject;
        upload.DriveId.Should().Be(CanonicalDrive, "placed in A's secure container before the upload");
        world.PermanentlyDeletedItems.Should().Equal(new[] { upload }, "this request's own upload is removed");
        world.SpeItems.Should().ContainKey(canonicalAItemId).And.ContainKey(canonicalBItemId, "neither canonical's file is touched");
        askedWithB.Should().Be(0, "the copy never takes B's owner");
        Fixture.Logs.Should().ContainSingle(l => l.Message.StartsWith("office_copy_canonical_changed_after_upload"))
            .Which.Message.Should().NotContain(canonicalA.ToString()).And.NotContain(canonicalB.ToString());
    }

    // ── Must fire: the hash glitch — accepted before the upload, not found after it → refused (gate pass 1: fail closed) ─────

    [Fact]
    public async Task ACanonicalAcceptedBeforeTheUpload_NotFoundAfterIt_IsRefusedRetryable_OwnUploadRemoved_NoRow_LogsTheCode()
    {
        var world = NewWorld(realHash: false, claimed: true);
        // The real hash on the row (found before the upload); the world's SPE hash is the stand-in (none found after it).
        var (canonicalId, canonicalItemId) = world.SeedDocument(
            CanonicalDrive, CanonicalFileName, Content, linkedHash: SpeQuickXorHash.Compute(Content));
        SecureWhenTheCanonicalIsAParent(canonicalId);

        var refused = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        await ShouldBeUndecidedRefusalAsync(refused, canonicalId);
        world.DocumentCreates.Should().Be(0, "no secure-owned, unlinked row");
        world.CreatedDocumentRequests.Should().BeEmpty();
        world.FinalizationPayloads.Should().BeEmpty();
        var upload = world.UploadedItems.Should().ContainSingle().Subject;
        upload.DriveId.Should().Be(CanonicalDrive, "placed in the canonical's secure container before the upload");
        world.PermanentlyDeletedItems.Should().Equal(new[] { upload }, "this request's own upload is removed");
        world.SpeItems.Should().ContainKey(canonicalItemId, "the canonical's file is untouched");
        Fixture.Logs.Should().ContainSingle(l => l.Message.StartsWith("office_copy_canonical_not_found_after_upload"))
            .Which.Message.Should().NotContain(canonicalId.ToString()).And.NotContain(CopyFileName);
    }

    // ── Must not fire ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ACopyOfANonSecureCanonical_SavesAsToday_Linked_InThePicksContainer_TodaysOwner()
    {
        var world = NewWorld(realHash: true, claimed: true);
        var (canonicalId, _) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);

        var response = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var created = world.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.ContainerId.Should().Be(PickContainer);
        created.OwningTeamId.Should().Be(RecordOwnershipResolverDouble.DefaultTeamId);
        world.Documents.Values.Single(r => r.Id != canonicalId).CanonicalDocumentId.Should().Be(canonicalId);
        world.DocumentReads.Should().NotContain(canonicalId.ToString("D"), "an ordinary canonical's row is never read for placement");
        world.DeletedItemIds.Should().BeEmpty();
    }

    [Fact]
    public async Task AStampedWordCreate_RunsNoLookupBeforeTheUpload()
    {
        var world = NewWorld(realHash: true, claimed: true);
        var docx = MinimalDocx.Create("Task 162 stamped create");

        var response = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave("Brief.docx", docx));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var uploaded = world.SpeItems.Values.Should().ContainSingle().Subject.Versions.Single();
        OfficeDocumentStamp.TryReadStamp(uploaded).Should().NotBeNull("the bytes were stamped");
        world.CanonicalHashQueries.Should().ContainSingle("only the identity read after the upload; none before it")
            .Which.Should().Be(SpeQuickXorHash.Compute(uploaded));
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Gate F1: a copy saved (202) into the canonical's secure container, and its created row.</summary>
    private async Task<(OfficeVersionSaveWorld World, OfficeVersionSaveWorld.DocumentRow Copy)> SaveACopyPlacedInTheCanonicalsSecureContainerAsync()
    {
        var world = NewWorld(realHash: true, claimed: true);
        var (canonicalId, _) = world.SeedDocument(CanonicalDrive, CanonicalFileName, Content);
        SecureWhenTheCanonicalIsAParent(canonicalId);

        var response = await PostAsync(OfficeVersionSaveWorld.NewDocumentSave(CopyFileName, Content));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var copy = world.Documents.Values.Single(r => r.Id != canonicalId);
        copy.DriveId.Should().Be(CanonicalDrive);
        copy.CanonicalDocumentId.Should().Be(canonicalId);
        return (world, copy);
    }

    /// <summary>The production pointer check (the host's <see cref="RecordContainerResolver"/> over this world), as a download asks it.</summary>
    private async Task<bool> PointerAllowedAsync(Guid documentId, string? driveId, string? itemId)
    {
        using var scope = Fixture.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<RecordContainerResolver>()
            .IsDocumentPointerContainerAllowedAsync(documentId, driveId, itemId);
    }

    private OfficeVersionSaveWorld NewWorld(bool realHash, bool claimed)
    {
        var world = Fixture.UseNewWorld();
        world.UsesSpeQuickXorHash = realHash;
        world.AnswersSecureContainerClaimants = true;
        if (claimed)
        {
            world.SecureRecords[("sprk_project", SecureProject)] = CanonicalDrive;
        }

        return world;
    }

    /// <summary>A copy of the canonical is Secure: the owner is the Secure team whenever the canonical is a Secure-only parent.</summary>
    private void SecureWhenTheCanonicalIsAParent(Guid canonicalId) =>
        Fixture.Ownership.AnswerFor = context =>
            context.SecureOnlyParents.Any(p => p.RecordId == canonicalId)
                ? RecordOwnerResolution.Owned(SecureTeam) with { IsSecureOwner = true }
                : null;

    /// <summary>
    /// Fix round 1 (item 12, decision D2): the owner question with the canonical as a Secure-only parent gives no answer, refused
    /// (an unresolved parent) or faulting; every other question is answered as the host's default.
    /// </summary>
    private void SecureStatusUndecidedWhenTheCanonicalIsAParent(Guid canonicalId, string why) =>
        Fixture.Ownership.AnswerFor = context =>
        {
            if (!context.SecureOnlyParents.Any(p => p.RecordId == canonicalId))
                return null;
            if (why == "the owner question faults")
                throw new InvalidOperationException("Test: the owner question faulted (task 162 K2).");
            return RecordOwnerResolution.Refused(RecordOwnerRefusal.ParentUnresolved, "Test: a parent could not be read (task 162 K2).");
        };

    /// <summary>The same save, naming no target record (the Word ribbon quick-save's shape).</summary>
    private static SaveRequest WithNoTarget(SaveRequest save) => save with { TargetEntity = null };

    /// <summary>M5's undecided refusal: OFFICE_014, retryable, naming nothing (no record, no container, no "secure").</summary>
    private static async Task ShouldBeUndecidedRefusalAsync(HttpResponseMessage refused, Guid canonicalId)
    {
        var text = await refused.Content.ReadAsStringAsync();
        refused.IsSuccessStatusCode.Should().BeFalse(text);
        var body = JsonNode.Parse(text)!;
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014", text);
        body["retryable"]!.GetValue<bool>().Should().BeTrue("undecided: a retry may succeed");
        text.Should().NotContainEquivalentOf("secure");
        text.Should().NotContain(canonicalId.ToString()).And.NotContain(CanonicalDrive).And.NotContain(SecureTeam.ToString());
    }

    /// <summary>A refusal's identifying fields: everything but the per-request correlation and trace ids.</summary>
    private static string RefusalShape(string json)
    {
        var node = JsonNode.Parse(json)!.AsObject();
        foreach (var name in node.Select(p => p.Key).Where(k =>
                     k.Equals("correlationId", StringComparison.OrdinalIgnoreCase)
                     || k.Equals("traceId", StringComparison.OrdinalIgnoreCase)
                     || k.Equals("instance", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            node.Remove(name);
        }

        return node.ToJsonString();
    }

    /// <summary>Fix round 1 (item 12): the unlinked-copy code, once, with the save's own job id and nothing else.</summary>
    private void ShouldHaveLoggedUnlinked(string acceptedResponse)
    {
        var jobId = JsonNode.Parse(acceptedResponse)!.AsObject()
            .Single(p => p.Key.Equals("jobId", StringComparison.OrdinalIgnoreCase)).Value!.GetValue<string>();
        var logged = Fixture.Logs.Should().ContainSingle(l => l.Message.StartsWith("office_copy_rights_undecided_saved_unlinked")).Subject;
        logged.Level.Should().Be(LogLevel.Warning);
        logged.Message.Should().Contain(jobId).And.NotContain(CopyFileName).And.NotContain(CanonicalDrive);
    }

    private Task<HttpResponseMessage> PostAsync(SaveRequest save) =>
        Fixture.CreateClient().PostAsJsonAsync("/api/office/save", save);

    private static async Task ShouldBePlacementRefusalAsync(OfficeVersionSaveWorld world, HttpResponseMessage refused, Guid canonicalId)
    {
        var text = await refused.Content.ReadAsStringAsync();
        refused.IsSuccessStatusCode.Should().BeFalse(text);
        var body = JsonNode.Parse(text)!;
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014");
        body["retryable"]!.GetValue<bool>().Should().BeFalse("the destination cannot be made secure; a retry does not change it");
        text.Should().NotContain(canonicalId.ToString()).And.NotContain(SecureProject.ToString())
            .And.NotContain(CanonicalDrive).And.NotContain(SecureTeam.ToString());
        ShouldHaveWrittenNothing(world);
    }

    /// <summary>The post-upload refusal: OFFICE_014, not retryable, naming nothing; no document row; the canonical's file untouched.</summary>
    private static async Task ShouldBeRefusedAfterTheUploadAsync(
        OfficeVersionSaveWorld world, HttpResponseMessage refused, Guid canonicalId, string canonicalItemId)
    {
        var text = await refused.Content.ReadAsStringAsync();
        var body = JsonNode.Parse(text)!;
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014", text);
        body["retryable"]!.GetValue<bool>().Should().BeFalse();
        text.Should().NotContain(canonicalId.ToString()).And.NotContain(CanonicalDrive);
        world.DocumentCreates.Should().Be(0, "no document row");
        world.FinalizationPayloads.Should().BeEmpty();
        world.SpeItems.Should().ContainKey(canonicalItemId, "the canonical's file is untouched");
    }

    /// <summary>Fix round 1 (item 2): the error-level alert for an own upload that was not removed, ids and a code only.</summary>
    private void ShouldHaveAlertedNotRemoved((string DriveId, string ItemId) upload)
    {
        var alert = Fixture.Logs.Should().ContainSingle(l => l.Message.StartsWith("office_copy_upload_not_removed")).Subject;
        alert.Level.Should().Be(LogLevel.Error);
        alert.Message.Should().Contain(upload.DriveId).And.Contain(upload.ItemId).And.NotContain(CopyFileName, "ids and a code only");
    }

    /// <summary>No job row, no SPE upload, no document, no finalization message, no delete.</summary>
    private static void ShouldHaveWrittenNothing(OfficeVersionSaveWorld world)
    {
        world.ShouldHaveWrittenNothing();
        world.CreatedDocumentRequests.Should().BeEmpty();
        world.DeletedItemIds.Should().BeEmpty();
    }

    /// <summary>The answer with the job's own id and URLs removed (they differ between any two saves).</summary>
    private static string WithoutJobIdentity(string json)
    {
        var node = JsonNode.Parse(json)!.AsObject();
        foreach (var name in node.Select(p => p.Key).Where(k =>
                     k.Equals("jobId", StringComparison.OrdinalIgnoreCase)
                     || k.Equals("statusUrl", StringComparison.OrdinalIgnoreCase)
                     || k.Equals("streamUrl", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            node.Remove(name);
        }

        return node.ToJsonString();
    }
}

/// <summary>
/// Task 162: the shared Office version-save host (<see cref="OfficeVersionSaveTestWebAppFactory"/>, shared-host mode) with a log
/// capture, emptied before every test, so the copy guard's alert and hash-glitch code are observable. One host per class.
/// Fix round 1 (item 2): each request's <c>RequestAborted</c> is a token this host can cancel
/// (<see cref="AbortTheCurrentRequest"/>), as a client that disconnects mid-save does; the connection itself stays open, so the
/// test still reads what the server did.
/// </summary>
public sealed class OfficeCopyOfSecureCanonicalHost : OfficeVersionSaveTestWebAppFactory
{
    private readonly ConcurrentQueue<(LogLevel Level, string Message)> _logs = new();
    private CancellationTokenSource? _currentRequest;

    public OfficeCopyOfSecureCanonicalHost()
    {
        SharedHost.Register(() => _logs.Clear());
    }

    /// <summary>What <c>OfficeService</c> logged during the current test.</summary>
    public IReadOnlyList<(LogLevel Level, string Message)> Logs => _logs.ToArray();

    /// <summary>Fix round 1 (item 2): cancels the <c>RequestAborted</c> token of the request in progress.</summary>
    public void AbortTheCurrentRequest() => Volatile.Read(ref _currentRequest)?.Cancel();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureLogging(logging => logging.AddProvider(new CaptureProvider(_logs)));
        builder.ConfigureServices(services => services.AddSingleton<IStartupFilter>(new AbortableRequests(this)));
    }

    /// <summary>Gives every request a <c>RequestAborted</c> token that <see cref="AbortTheCurrentRequest"/> cancels.</summary>
    private sealed class AbortableRequests(OfficeCopyOfSecureCanonicalHost host) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                using var abort = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                var original = context.Features.Get<IHttpRequestLifetimeFeature>();
                context.Features.Set<IHttpRequestLifetimeFeature>(new AbortableLifetime(abort, original));
                Volatile.Write(ref host._currentRequest, abort);
                try
                {
                    await nextMiddleware();
                }
                finally
                {
                    Interlocked.CompareExchange(ref host._currentRequest, null, abort);
                }
            });
            next(app);
        };
    }

    private sealed class AbortableLifetime(CancellationTokenSource abort, IHttpRequestLifetimeFeature? original) : IHttpRequestLifetimeFeature
    {
        public CancellationToken RequestAborted
        {
            get => abort.Token;
            set { }
        }

        public void Abort() => original?.Abort();
    }

    private sealed class CaptureProvider(ConcurrentQueue<(LogLevel Level, string Message)> sink) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) =>
            categoryName == typeof(OfficeService).FullName ? new CaptureLogger(sink) : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public void Dispose()
        {
        }
    }

    private sealed class CaptureLogger(ConcurrentQueue<(LogLevel Level, string Message)> sink) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => sink.Enqueue((logLevel, formatter(state, exception)));
    }
}
