// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/OfficeVersionSave/**`
//   - Justification: spaarkeai-word-add-in-r1 task 155f (#3879) — uac-r2's gate conditions and field-mapping-r1's nit on PR #3987:
//     C1 a decided Access Permission without its own-narrowing record never creates a wider document (a Resolved C's save is refused
//     before any write; a D3 save takes the provisional Restricted); N1 the worker never creates a document of a carried filed
//     decision that names no owner team.

using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// Task 155f: C1 over the shared host (<see cref="EmailFilingSaveHost"/>, the REAL route, <c>OfficeService</c>, create-time helper
/// and persistence) in an environment whose documents have no <c>sprk_accessinheritance</c> column, so the new-document decision
/// raises a value it cannot record; N1 over the REAL worker (<see cref="CarriedFilingWorker"/>) running the message the save queued.
/// </summary>
[Trait("status", "task-155f-word-add-in-r1")]
public sealed class OfficeEmailSaveFilingGateTests
    : SharedHostTest<OfficeVersionSaveEmailFilingHost>, IClassFixture<OfficeVersionSaveEmailFilingHost>
{
    public OfficeEmailSaveFilingGateTests(OfficeVersionSaveEmailFilingHost fixture)
        : base(fixture)
    {
    }

    // ── C1: a decided value without its record ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task C1_ResolvedToX_ADecidedRestrictedWithoutItsRecord_IsRefused_NotRetryableOffice014_NothingWritten()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        host.DocumentsLackAccessRecordColumn = true;
        host.World.EmailFiling.SeedParentAccess("sprk_project", EmailFilingSaveHost.X, EmailFilingSaveHost.Restricted);

        var refused = await host.SaveAsync();

        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014", "a value the create cannot record is not decided");
        body["retryable"]!.GetValue<bool>().Should().BeFalse();
        body.ToJsonString().Should().NotContain(EmailFilingSaveHost.X.ToString()).And.NotContain(EmailFilingSaveHost.XName);
        host.ShouldHaveWrittenNothing();
    }

    [Fact]
    public async Task C1_D3_ADecidedRestrictedWithoutItsRecord_TheEmlIsProvisionalRestricted_NeverStandard()
    {
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.DocumentsLackAccessRecordColumn = true;
        host.World.EmailFiling.SeedParentAccess("sprk_matter", EmailFilingSaveHost.Y, EmailFilingSaveHost.Restricted);

        var response = await host.SaveAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var eml = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        eml.AccessPermission.Should().Be(EmailFilingSaveHost.Restricted, "never Standard: the pick gives Restricted");
        var (record, unreadable) = AccessInheritance.Parse(eml.AccessInheritanceRecord);
        unreadable.Should().BeFalse();
        record!.OwnPermission.Should().Be(EmailFilingSaveHost.Restricted);
        record.OwnProvisional.Should().BeTrue("the D3 fallback: the reconciler releases it once the value can be recorded");
        eml.RelatedCommunicationId.Should().Be(host.CommunicationId, "linked to C in the same create");
        eml.Association!.RecordId.Should().Be(EmailFilingSaveHost.Y, "owner D3: the pick");
    }

    // ── N1: a carried filed decision with no owner team ──────────────────────────────────────────────────────────

    [Fact]
    public async Task N1_ACarriedFiledDecisionWithNoTeam_NoAttachmentChildIsCreated()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        (await host.SaveAsync()).StatusCode.Should().Be(HttpStatusCode.Accepted);
        var worker = new CarriedFilingWorker(id => host.World.EmailFiling.CommunicationRow(id));

        var payload = SavedPayloadWithoutTeam(host, withAttachments: true, withoutDocumentId: false);
        (await worker.Worker.ProcessAsync(CarriedFilingWorker.Message(payload), CancellationToken.None)).IsSuccess
            .Should().BeFalse("#4848: a first save whose attachments are not saved fails, and is retried");

        worker.Created.Should().BeEmpty(
            "a child of a filed .eml takes the .eml's owner; without it the owner would come from the pick, not the filing");
    }

    [Fact]
    public async Task N1_TheFallbackCreate_WithACarriedFiledDecisionAndNoTeam_CreatesNothing_AndFailsTheMessage()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        (await host.SaveAsync()).StatusCode.Should().Be(HttpStatusCode.Accepted);
        var worker = new CarriedFilingWorker(id => host.World.EmailFiling.CommunicationRow(id));

        var payload = SavedPayloadWithoutTeam(host, withAttachments: false, withoutDocumentId: true);
        (await worker.Worker.ProcessAsync(CarriedFilingWorker.Message(payload), CancellationToken.None)).IsSuccess
            .Should().BeFalse("an incomplete carried decision is never created");

        worker.Created.Should().BeEmpty();
    }

    /// <summary>The finalization payload the save queued, with its carried owner team removed (an incomplete message).</summary>
    private static JsonElement SavedPayloadWithoutTeam(EmailFilingSaveHost host, bool withAttachments, bool withoutDocumentId)
    {
        var queued = host.World.FinalizationPayloads.Should().ContainSingle("the save queued one finalization message").Subject;
        var node = JsonNode.Parse(queued.GetRawText())!.AsObject();
        node["EmailFilingDecision"]!["Outcome"]!.ToString().Should().NotBeNullOrEmpty("precondition: the save carried its decision");
        node.Remove("OwningTeamId").Should().BeTrue("precondition: the save carried its owner team");
        node["EmailMetadata"]!["HasAttachments"] = withAttachments;
        node["TriggerAiProcessing"] = false;
        if (withoutDocumentId)
            node.Remove("DocumentId");
        return JsonSerializer.SerializeToElement(node);
    }
}
