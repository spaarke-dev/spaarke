// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/OfficeVersionSave/**`
//   - Justification: spaarkeai-word-add-in-r1 task 155b-2 (#3879), owner rule M6 — the Outlook .eml's Access Permission and its link to
//     C are decided in the create, so an external contact of the record never sees it before any reconciler pass. The Office host
//     cannot show external visibility, so each test runs the REAL Office save, then reads the .eml exactly as it was created (its
//     sprk_accesspermission and sprk_relatedcommunication) through the REAL document narrowing over the external harness of
//     EmailDocumentFilingMirrorExternalPlaneTests (ExternalMultiRootDocumentRouteTests.Fixture, task 160's communication leg).

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Membership;
using Sprk.Bff.Api.Tests.Api.ExternalAccess;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

[Trait("status", "task-155b2-word-add-in-r1")]
[Trait("category", "external-access")]
public sealed class OfficeEmailSaveFilingAtCreateExternalPlaneTests
    : SharedHostTest<OfficeVersionSaveEmailFilingHost>,
        IClassFixture<OfficeVersionSaveEmailFilingHost>,
        IClassFixture<ExternalMultiRootDocumentRouteTests.Fixture>
{
    private const int Standard = EmailFilingSaveHost.Standard;
    private const int Restricted = EmailFilingSaveHost.Restricted;

    private readonly ExternalMultiRootDocumentRouteTests.Fixture _fixture;

    public OfficeEmailSaveFilingAtCreateExternalPlaneTests(
        ExternalMultiRootDocumentRouteTests.Fixture fixture, OfficeVersionSaveEmailFilingHost saveHost)
        : base(saveHost)
    {
        _fixture = fixture;
        _fixture.Reset();
    }

    [Fact]
    public async Task M6a_AnUnfiledHandRestrictedC_TheEmlIsCreatedRestricted_LinkedToC_TeamOwned_AndHiddenBeforeAnyReconcilerPass()
    {
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(host.CommunicationId, accessPermission: Restricted);

        var created = await SavedEmlAsync(host);

        created.AccessPermission.Should().Be(Restricted, "C is Restricted, so its new document is, in the create");
        created.RelatedCommunicationId.Should().Be(host.CommunicationId);
        created.OwningTeamId.Should().NotBeNull().And.NotBe(Guid.Empty, "team-owned, never app-owned");
        var (eml, plain) = Export(created, host.CommunicationId, Restricted);
        var narrowing = await NarrowAsync(eml, plain);
        narrowing.IsVisible(Guid.Parse(eml)).Should().BeFalse("hidden from a contact of the record before any reconciler pass");
        narrowing.IsVisible(Guid.Parse(plain)).Should().BeTrue("must-not-fire: the record's own document");
    }

    [Fact]
    public async Task M6b_AStandardCWithAnInheritedRestrictedValue_TheEmlIsCreatedRestricted()
    {
        var z = Guid.NewGuid();
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Suggested, primary: new EntityReference("sprk_matter", z), accessPermission: Standard);
        host.World.EmailFiling.SeedParentAccess("sprk_matter", z, Restricted);

        var created = await SavedEmlAsync(host);

        created.AccessPermission.Should().Be(Restricted, "C's own value is Standard, but what C inherits is Restricted");
        created.RelatedCommunicationId.Should().Be(host.CommunicationId);
        var (eml, _) = Export(created, host.CommunicationId, Standard);
        (await NarrowAsync(eml)).IsVisible(Guid.Parse(eml)).Should().BeFalse();
    }

    [Fact]
    public async Task M6c_MustFire_AnEmlCreatedUnderACThatReadsRestricted_IsHiddenFromAnExternalCaller_ByItsOwnAccessPermission()
    {
        // C is unfiled and reads Restricted, so C is the top of the new document's filing through the link the decision stages
        // (sprk_relatedcommunication = C). The .eml is exported WITHOUT that link: only the Access Permission written in its create
        // can hide it. Must fire: hidden. Must not fire: the record's own plain document stays visible.
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(host.CommunicationId, accessPermission: Restricted);

        var created = await SavedEmlAsync(host);

        created.AccessPermission.Should().Be(Restricted, "decided in the create from C, through the staged link");
        var (eml, plain) = Export(created, host.CommunicationId, Restricted, withLink: false);
        var narrowing = await NarrowAsync(eml, plain);
        narrowing.IsVisible(Guid.Parse(eml)).Should().BeFalse("its own Restricted alone hides it");
        narrowing.ReasonFor(Guid.Parse(eml)).Should().Be(DocumentNarrowingReason.OwnRestricted);
        narrowing.IsVisible(Guid.Parse(plain)).Should().BeTrue();
    }

    [Fact]
    public async Task M6d_CFiledToAStandardMatter_AndSetRestrictedByHand_TheEmlTakesTheMattersValue_AndIsHidden_WhileCStillReadsRestricted()
    {
        var matter = Guid.NewGuid();
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Resolved, primary: new EntityReference("sprk_matter", matter),
            accessPermission: Restricted);

        var created = await SavedEmlAsync(host);

        created.Association!.RecordId.Should().Be(matter, "filed like C");
        created.AccessPermission.Should().Be(Standard, "the matter's value: C's own narrowing is C's, not its documents'");
        created.RelatedCommunicationId.Should().Be(host.CommunicationId);
        host.CommunicationWrites.Should().BeEmpty("C still reads Restricted");
        host.World.EmailFiling.CommunicationRow(host.CommunicationId)
            .GetAttributeValue<OptionSetValue>("sprk_accesspermission").Value.Should().Be(Restricted);
        var (eml, _) = Export(created, host.CommunicationId, Restricted);
        // Decision B (uac-r2, 2026-12-09, master 66afbee208): a document hidden because its communication's own Access Permission
        // reads Restricted says CommunicationRestricted (it hides exactly as CommunicationHidden did).
        (await NarrowAsync(eml)).ReasonFor(Guid.Parse(eml)).Should().Be(DocumentNarrowingReason.CommunicationRestricted);
    }

    private static async Task<CreateDocumentRequest> SavedEmlAsync(EmailFilingSaveHost host)
    {
        var response = await host.SaveAsync();
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
    }

    /// <summary>
    /// Seeds the external Web API with the .eml exactly as the save created it (on the record its direct lookup names, with its own
    /// Access Permission and its communication link), C (not internal-only, its thread Open, its stored Access Permission
    /// <paramref name="communicationAccess"/>, no retry marker), and a plain document of the same record. Without
    /// <paramref name="withLink"/> the .eml is exported with no communication link, so only its own Access Permission can hide it.
    /// </summary>
    private (string Eml, string Plain) Export(
        CreateDocumentRequest created, Guid communication, int communicationAccess, bool withLink = true)
    {
        var link = withLink ? created.RelatedCommunicationId : null;
        var data = _fixture.Data;
        var record = created.Association!.RecordId;
        data.AddOpenRoot(ExternalGrantRootType.Matter, record);
        var plain = data.AddDocument("matters", record, "a document of the record that is not an email's");
        var eml = data.AddDocument("matters", record, "the saved .eml");
        data.SetColumn("sprk_documents", "sprk_documentid", eml, "sprk_accesspermission", created.AccessPermission);
        data.SetColumn("sprk_documents", "sprk_documentid", eml, "_sprk_relatedcommunication_value", link?.ToString());
        var filing = new List<(string Column, string Target, Guid Id)> { ("sprk_matter", "sprk_matter", record) };
        if (link is { } linked)
            filing.Add(("sprk_relatedcommunication", "sprk_communication", linked));
        data.AddFilingRow("sprk_document", Guid.Parse(eml), filing.ToArray());
        data.AddFilingRow("sprk_document", Guid.Parse(plain), ("sprk_matter", "sprk_matter", record));

        var thread = Guid.NewGuid();
        data.AddThread(thread, (int)ThreadPrivacyState.Open);
        data.AddCommunication(communication, internalOnly: false, thread);
        data.SetColumn("sprk_communications", "sprk_communicationid", communication.ToString(), "sprk_accesspermission", communicationAccess);
        data.SetColumn("sprk_communications", "sprk_communicationid", communication.ToString(), EmailFilingMirrorWorld.Marker, null);
        data.AddFilingRow("sprk_communication", communication, ("sprk_regardingmatter", "sprk_matter", record));
        return (eml, plain);
    }

    private Task<DocumentNarrowingResult> NarrowAsync(params string[] documents) =>
        _fixture.Data.NewService().ReadAndNarrowDocumentsAsync(documents.Select(Guid.Parse).ToList(), CancellationToken.None);
}
