// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/OfficeVersionSave/**`
//   - Justification: spaarkeai-word-add-in-r1 task 161 (ISS-048, #3988; uac-r2 194b R4-2) — on the regular container path (the
//     pick, D3; a Word document save; a standalone attachment kept on the pick; a save with no record) a document whose owner is a
//     Secure Record owner is refused before any write when its container is not a secure record's own (task 155f C2's rule). SPE
//     permissions are additive-only, so a secure-owned document in a shared container cannot be undone. Closed test set:
//     projects/spaarkeai-word-add-in-r1/notes/161-notes.md.

using System.Net;
using System.Net.Http.Json;
using System.Text;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// Task 161 over the shared host (<see cref="EmailFilingSaveHost"/>: the REAL route, <c>OfficeService</c>, container resolver and
/// persistence). The document owner is the host's ownership double; the container is resolved from the world's records.
/// </summary>
[Trait("status", "task-161-word-add-in-r1")]
public sealed class OfficeSavePickPathSecureOwnerContainerTests
    : SharedHostTest<OfficeVersionSaveEmailFilingHost>, IClassFixture<OfficeVersionSaveEmailFilingHost>
{
    public OfficeSavePickPathSecureOwnerContainerTests(OfficeVersionSaveEmailFilingHost fixture)
        : base(fixture)
    {
    }

    /// <summary>A secure matter C is suggested to (the communication's ancestry makes the owner secure).</summary>
    private static readonly Guid SecureMatterZ = Guid.Parse("16100000-0000-4000-8000-0000000000a1");

    /// <summary>A SECURE matter picked in the pane, with its own container.</summary>
    private static readonly Guid SecurePick = Guid.Parse("16100000-0000-4000-8000-0000000000a2");

    private static readonly Guid SecureTeam = Guid.Parse("16100000-0000-4000-8000-0000000000f5");
    private const string SecurePickContainer = "b!secure-pick-161";
    private const string PickName = "Matter Y (161)";

    private static RecordOwnerResolution SecureOwner() => RecordOwnerResolution.Owned(SecureTeam) with { IsSecureOwner = true };

    // ── Must fire: a secure owner whose container is not a secure record's own is refused before any write ──────────────

    [Fact]
    public async Task EmailOnThePick_CSuggestedToASecureMatter_TheOwnerIsSecure_ThePicksContainerIsNot_IsRefusedOffice014_NothingWritten()
    {
        using var host = PickPathEmail();
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var refused = await host.SaveAsync();

        await ShouldBeRefusedAsync(host, refused);
    }

    [Fact]
    public async Task EmailOnThePick_ANewCapture_TheOwnerIsSecure_ThePicksContainerIsNot_IsRefusedOffice014_NothingWritten()
    {
        using var host = new EmailFilingSaveHost(Fixture);
        host.World.RecordNames[("sprk_matter", EmailFilingSaveHost.Y)] = PickName;
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var refused = await host.SaveAsync();

        await ShouldBeRefusedAsync(host, refused);
    }

    [Fact]
    public async Task StandaloneAttachmentOnThePick_TheOwnerIsSecure_ThePicksContainerIsNot_IsRefusedOffice014_NothingWritten()
    {
        using var host = PickPathEmail();
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var refused = await host.SendAsync(Post(OfficeAttachmentSaveFollowsEmailFilingTests.AttachmentSave()));

        await ShouldBeRefusedAsync(host, refused);
    }

    [Fact]
    public async Task WordDocumentSave_TheOwnerIsSecure_ThePicksContainerIsNot_IsRefusedOffice014_NothingWritten()
    {
        using var host = new EmailFilingSaveHost(Fixture);
        host.World.RecordNames[("sprk_matter", EmailFilingSaveHost.Y)] = PickName;
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var refused = await host.SendAsync(Post(DocumentSave(target: EmailFilingSaveHost.Y)));

        await ShouldBeRefusedAsync(host, refused);
    }

    [Fact]
    public async Task NoRecordSave_TheOwnerIsSecure_TheCallersFallbackContainerIsNot_IsRefusedOffice014_NothingWritten()
    {
        using var host = new EmailFilingSaveHost(Fixture);
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var refused = await host.SendAsync(Post(DocumentSave(target: null)));

        await ShouldBeRefusedAsync(host, refused);
    }

    // ── Fail closed: a container that cannot be determined refuses (the resolver throws before the check) ───────────────

    [Fact]
    public async Task ThePicksRecordReadFaults_TheOwnerIsSecure_IsRefused_NothingWritten()
    {
        using var host = new EmailFilingSaveHost(Fixture);
        host.World.FaultingRecordReads.Add(("sprk_matter", EmailFilingSaveHost.Y));
        host.World.SecureRecords[("sprk_matter", SecurePick)] = SecurePickContainer; // sprk_matter is securable: its row is read
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var refused = await host.SendAsync(Post(DocumentSave(target: EmailFilingSaveHost.Y)));

        // The save's existing answer to a fault (unchanged by task 161): a transient server fault, retryable, never a pass.
        var body = await host.RefusalAsync(refused);
        refused.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_INTERNAL");
        body["retryable"]!.GetValue<bool>().Should().BeTrue();
        body.ToJsonString().Should().NotContain(EmailFilingSaveHost.Y.ToString());
        ShouldHaveWrittenNothing(host);
    }

    [Fact]
    public async Task ThePickIsSecureWithNoContainerOfItsOwn_TheOwnerIsSecure_IsRefused_NothingWritten()
    {
        using var host = new EmailFilingSaveHost(Fixture);
        host.World.SecureRecords[("sprk_matter", EmailFilingSaveHost.Y)] = ""; // the resolver's FailClosed
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var refused = await host.SendAsync(Post(DocumentSave(target: EmailFilingSaveHost.Y)));

        // The resolver's own refusal (unchanged by task 161): it names the PICKED record, which the caller chose.
        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("secure_record_container_missing");
        body["retryable"]!.GetValue<bool>().Should().BeFalse();
        ShouldHaveWrittenNothing(host);
    }

    // ── Must not fire ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ASecureOwner_WithTheSecurePicksOwnContainer_IsSavedInThatContainer()
    {
        using var host = new EmailFilingSaveHost(Fixture);
        host.World.SecureRecords[("sprk_matter", SecurePick)] = SecurePickContainer;
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var response = await host.SaveAsync(pick: SecurePick);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var created = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.ContainerId.Should().Be(SecurePickContainer, "the secure record's own container");
        created.OwningTeamId.Should().Be(SecureTeam);
    }

    [Fact]
    public async Task ANonSecureOwner_OnThePick_IsSavedInThePicksContainer()
    {
        using var host = PickPathEmail();

        var response = await host.SaveAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var created = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.ContainerId.Should().Be(EmailFilingSaveHost.DefaultContainer);
        created.OwningTeamId.Should().Be(RecordOwnershipResolverDouble.DefaultTeamId);
        created.Association!.RecordId.Should().Be(EmailFilingSaveHost.Y, "owner D3: the pick is kept");
    }

    [Fact]
    public async Task ANonSecureOwner_WordDocumentSave_IsSavedInThePicksContainer()
    {
        using var host = new EmailFilingSaveHost(Fixture);

        var response = await host.SendAsync(Post(DocumentSave(target: EmailFilingSaveHost.Y)));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        host.World.CreatedDocumentRequests.Should().ContainSingle().Which.ContainerId.Should().Be(EmailFilingSaveHost.DefaultContainer);
    }

    [Fact]
    public async Task ANonSecureOwner_NoRecordSave_IsSavedInTheCallersFallbackContainer()
    {
        using var host = new EmailFilingSaveHost(Fixture);

        var response = await host.SendAsync(Post(DocumentSave(target: null)));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var created = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.ContainerId.Should().Be(EmailFilingSaveHost.DefaultContainer);
        created.Association.Should().BeNull("no record was picked");
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>An Outlook email save on the pick path (D3): C exists and is Suggested to a secure matter Z, so the .eml stays on
    /// the pick Y (a matter that is not secure, with no business-unit container: the configured default).</summary>
    private EmailFilingSaveHost PickPathEmail()
    {
        var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Suggested, primary: new EntityReference("sprk_matter", SecureMatterZ));
        host.World.RecordNames[("sprk_matter", EmailFilingSaveHost.Y)] = PickName;
        return host;
    }

    /// <summary>A Word pane save creating a document: plain bytes the stamper passes through, to <paramref name="target"/> or to no
    /// record (the ribbon quick-save).</summary>
    private static SaveRequest DocumentSave(Guid? target) => new()
    {
        ContentType = SaveContentType.Document,
        TargetEntity = target is { } id ? new SaveEntityReference { EntityType = "matter", EntityId = id } : null,
        Document = new DocumentMetadata
        {
            FileName = "Notes.txt",
            ContentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes($"Notes for 161 {Guid.NewGuid()}")),
        },
    };

    private static HttpRequestMessage Post(SaveRequest request) =>
        new(HttpMethod.Post, "/api/office/save") { Content = JsonContent.Create(request) };

    private static async Task ShouldBeRefusedAsync(EmailFilingSaveHost host, HttpResponseMessage refused)
    {
        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014");
        body["retryable"]!.GetValue<bool>().Should().BeFalse("the destination cannot be made secure; a retry does not change it");
        body.ToJsonString().Should()
            .NotContain(EmailFilingSaveHost.Y.ToString()).And.NotContain(SecureMatterZ.ToString())
            .And.NotContain(PickName).And.NotContain(SecureTeam.ToString());
        ShouldHaveWrittenNothing(host);
    }

    /// <summary>No job row, no SPE upload, no document, no finalization message (Service Bus), no communication write.</summary>
    private static void ShouldHaveWrittenNothing(EmailFilingSaveHost host)
    {
        host.ShouldHaveWrittenNothing();
        host.World.CreatedDocumentRequests.Should().BeEmpty("no document create was even attempted");
        host.World.FinalizationMessageKeys.Should().BeEmpty("no finalization job is enqueued");
        host.World.DocumentUpdates.Should().BeEmpty();
    }
}
