// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/OfficeVersionSave/**`
//   - Justification: spaarkeai-word-add-in-r1 task 155b-2 review F1 (#3879) — the M5 access probe of an Outlook save whose C is a
//     Resolved email must be able to ask the caller's rights on EVERY table C's filing can be written to (the filing column map),
//     including the organization and service-request tables the upload map does not hold. Without it every save of an email filed
//     to an organization or a service request is refused.

using System.Net;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// Task 155b-2 F1: the save's M5 probe resolves the entity set of every table of the filing column map
/// (<see cref="EmailDocumentFilingMap"/>), the upload map first and <c>RegardingNameFields</c> after it, and an Outlook save of a
/// Resolved C filed to a matter and an organization is saved with both, or refused before any write when the caller may not file
/// to the organization.
/// </summary>
[Trait("status", "task-155b2-word-add-in-r1")]
public sealed class OfficeEmailSaveFilingOrganizationTests
    : SharedHostTest<OfficeVersionSaveEmailFilingHost>, IClassFixture<OfficeVersionSaveEmailFilingHost>
{
    public OfficeEmailSaveFilingOrganizationTests(OfficeVersionSaveEmailFilingHost fixture)
        : base(fixture)
    {
    }

    private static readonly Guid Matter = Guid.Parse("155b2f10-0000-4000-8000-0000000000a1");
    private static readonly Guid Organization = Guid.Parse("155b2f10-0000-4000-8000-0000000000a2");

    // ── (a) Guard: every table the filing column map can write resolves for the probe ────────────────────────────

    [Fact]
    public void EveryTargetTableOfTheFilingColumnMap_ResolvesToAnEntitySet_ForTheSavesAccessProbe()
    {
        var tables = EmailDocumentFilingMap.RelatedFields
            .Concat(EmailDocumentFilingMap.DirectFields)
            .Select(f => f.TargetEntityLogicalName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        tables.Should().Contain(["sprk_organization", "sprk_servicerequest"], "the map writes their related columns");
        foreach (var table in tables)
        {
            OfficeService.TryResolveFilingEntitySet(table, out var entitySet).Should().BeTrue(
                $"the save asks the caller's rights on a {table} of C's filing; a miss refuses every save filed to one");
            entitySet.Should().NotBeNullOrWhiteSpace(table);
        }
    }

    [Fact]
    public void ATableThatResolvesNowhere_IsAMiss_FailClosed()
    {
        OfficeService.TryResolveFilingEntitySet("sprk_nosuchtable", out var entitySet).Should().BeFalse();
        entitySet.Should().BeEmpty();
        OfficeService.TryResolveFilingEntitySet(null, out _).Should().BeFalse();
    }

    // ── (b) C Resolved to a matter plus a related organization, full rights: saved with both ──────────────────────

    [Fact]
    public async Task ResolvedToAMatterAndAnOrganization_FullRights_IsSaved_AndTheEmlCarriesBoth()
    {
        using var host = ResolvedToMatterAndOrganization();

        var response = await host.SaveAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var created = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.Association!.Field.LogicalName.Should().Be("sprk_matter", "C's primary goes to its direct column");
        created.Association.RecordId.Should().Be(Matter);
        created.RelatedFiling.Should().ContainSingle().Which.Should().Be(
            new DocumentAssociationBind(EmailDocumentFilingMap.RelatedFieldFor("sprk_organization")!, Organization));
        created.RelatedCommunicationId.Should().Be(host.CommunicationId);
        host.CommunicationWrites.Should().BeEmpty("C is never moved");
    }

    // ── (c) The same, but the caller lacks AppendTo on the organization: the filter's 403, nothing written ────────

    [Fact]
    public async Task ResolvedToAMatterAndAnOrganization_NoAppendToOnTheOrganization_IsRefused_NothingWritten()
    {
        using var host = ResolvedToMatterAndOrganization();
        host.World.EmailFiling.SetCallerRights(Organization, DataverseAccessRightsMapper.FromAccessRightsString("ReadAccess"));

        var refused = await host.SaveAsync();

        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var text = await refused.Content.ReadAsStringAsync();
        var body = JsonNode.Parse(text)!;
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_009");
        body["reasonCode"]!.GetValue<string>().Should().Be("insufficient_rights");
        body["entityType"]!.GetValue<string>().Should().Be("matter", "the PICK's type");
        text.Should().NotContain(Organization.ToString()).And.NotContain("sprk_organization");
        host.ShouldHaveWrittenNothing();
    }

    private EmailFilingSaveHost ResolvedToMatterAndOrganization()
    {
        var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId,
            AssociationStatusCodes.Resolved,
            primary: new EntityReference("sprk_matter", Matter),
            alsoFiledTo: [new EntityReference("sprk_organization", Organization)]);
        return host;
    }
}
