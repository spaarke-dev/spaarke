using System.Reflection;
using FluentAssertions;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// uac-r2 condition (ii) on data-onboarding task 015 slice 4b (commit 4): an equality pin for each of the five BFF copies of a
/// shared refusal set (the <c>SharedColumnSetNoCopyGuardTests</c> baseline), so a drift in either direction fails here until the
/// copy is converted to read <see cref="RecordColumnSets"/> (follow-up #4408). Where a copy is intentionally wider than its shared
/// set, the overlap is pinned equal to the shared set AND the extra members are pinned to an exact, stated list.
/// </summary>
/// <remarks>
/// <para><b>The five copies.</b>
/// <c>RecordCreationService.AccessConferringColumns</c> (private, read by reflection) and
/// <c>RecordCreationService.AccessColumnsNeverMapped</c> equal <see cref="RecordColumnSets.SecureRootColumns"/>;
/// <c>EmailDocumentWriteGate.IdentityLinkColumns</c> is <see cref="RecordColumnSets.DocumentLinkColumns"/> plus <c>sprk_email</c>
/// and <c>sprk_isemailarchive</c>;
/// <c>EmailDocumentMappingTargets.AlwaysRefusedColumns</c> is <see cref="RecordColumnSets.DocumentLinkColumns"/> plus
/// <c>sprk_sourcetype</c>;
/// <c>AccessModelSourceColumns.Exact</c> names every member of <see cref="RecordColumnSets.ContactAccessColumns"/> ∪
/// <see cref="RecordColumnSets.OrganizationAccessColumns"/> but six (the five identity-collision columns, which its
/// <c>IdentityCollisionPrefix</c> covers, and <c>sprk_externalobjectidkey</c>, which nothing in it covers), three of the five
/// <see cref="RecordColumnSets.SecureRootColumns"/> (<c>sprk_issecure</c>, <c>sprk_accessinheritance</c>, <c>sprk_accesspermission</c>), and ten columns of
/// its own (a source refusal spanning several tables).</para>
/// <para>Pure data, no I/O: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</para>
/// </remarks>
public class SharedSetCopyPinTests
{
    [Fact]
    public void RecordCreationMappings_AccessConferringColumns_EqualsTheSecureRootColumns()
    {
        var field = typeof(RecordCreationService).GetField("AccessConferringColumns", BindingFlags.NonPublic | BindingFlags.Static);
        field.Should().NotBeNull("the copy is RecordCreationService.Mapping's private AccessConferringColumns (#4408)");
        var copy = (IReadOnlySet<string>)field!.GetValue(null)!;

        Lower(copy).Should().BeEquivalentTo(Lower(RecordColumnSets.SecureRootColumns));
    }

    [Fact]
    public void RecordCreationRepairs_AccessColumnsNeverMapped_IsTheSharedSet_NotACopy() =>
        RecordCreationService.AccessColumnsNeverMapped.Should().BeSameAs(RecordColumnSets.SecureRootColumns);

    [Fact]
    public void TheEmailDocumentRulesMarkerColumns_AreTheColumnsTheBffReads() =>
        EmailDocumentMappingRule.MarkerColumns.Should().BeEquivalentTo(
            ExternalDocumentNarrowing.EmailArchiveField,
            ExternalDocumentNarrowing.RelatedCommunicationAttribute,
            ExternalDocumentNarrowing.ParentDocumentAttribute);

    [Fact]
    public void TheEmailDocumentWriteGatesIdentityLinkColumns_AreTheDocumentLinkColumns_PlusExactlyTheEmailAndArchiveFlag() =>
        AssertSuperset(EmailDocumentWriteGate.IdentityLinkColumns, RecordColumnSets.DocumentLinkColumns,
            extras: ["sprk_email", "sprk_isemailarchive"]);

    [Fact]
    public void TheEmailDocumentMappingTargetsAlwaysRefusedColumns_AreTheDocumentLinkColumns_PlusExactlyTheSourceType() =>
        AssertSuperset(EmailDocumentMappingTargets.AlwaysRefusedColumns, RecordColumnSets.DocumentLinkColumns,
            extras: ["sprk_sourcetype"]);

    [Fact]
    public void TheAccessModelSourceColumnsExact_NamesEveryContactAndOrganizationAccessColumn_TheSystemUserSet_AndThreeSecureRootColumns()
    {
        var exact = Lower(AccessModelSourceColumns.Exact);
        var access = Lower(RecordColumnSets.ContactAccessColumns.Concat(RecordColumnSets.OrganizationAccessColumns));
        var secureRoot = Lower(RecordColumnSets.SecureRootColumns);

        // Since #4412 (the fix for #4409), Exact starts from the shared contact access set, so every contact and organization access
        // column is named, sprk_externalobjectidkey included.
        access.Except(exact).Should().BeEmpty("#4412 builds Exact from RecordColumnSets.ContactAccessColumns");
        access.Where(c => !AccessModelSourceColumns.Contains(c)).Should().BeEmpty();

        exact.Intersect(secureRoot).Order(StringComparer.Ordinal).Should().Equal("sprk_accessinheritance", "sprk_accesspermission", "sprk_issecure");

        // Its own members beyond the shared sets: the systemuser access columns (#4412, which now hold sprk_homeobjectid, sprk_hometenantid and sprk_primarycontact) and exactly eleven more.
        var systemUser = Lower(InheritedAccessPermission.AccessColumns[RecordContainerResolver.SystemUserEntity]);
        exact.Except(access).Except(secureRoot).Except(systemUser).Order(StringComparer.Ordinal).Should().Equal(
            "adx_identity_logonenabled",
            "adx_identity_passwordhash",
            "sprk_documentfilingpending",
            "sprk_dontmonitor",
            "sprk_firmhold",
            "sprk_graphdriveid",
            "sprk_graphitemid",
            "sprk_graphitemidbound",
            "sprk_isinternalonly",
            "sprk_restrictedbysubmission",
            "sprk_vendororg");
        exact.Should().Contain(systemUser, "#4412 adds the whole systemuser access set");
    }

    /// <summary>Data-onboarding task 015 slice 4d-4: a user's access columns live in the shared set; the BFF code that reads each column
    /// names it by its own constant.</summary>
    [Fact]
    public void TheSystemUserAccessColumns_AreTheBffsColumnConstants()
    {
        string[] constants =
        [
            ContactBindingDecision.HomeTenantIdColumn, ContactBindingDecision.HomeObjectIdColumn,
            DataverseContactIdentityStore.HomeTenantIdKeyColumn, DataverseContactIdentityStore.HomeObjectIdKeyColumn,
            DataverseContactIdentityStore.InternalEmailColumn,
            Sprk.Bff.Api.Services.ExternalAccess.AssignedAccessStore.PrimaryContactColumn,
            Sprk.Bff.Api.Services.ExternalAccess.AssignedAccessStore.IsExternalColumn,
            RecordContainerResolver.BusinessUnitLookupColumn, RecordContainerResolver.AzureAdObjectIdColumn,
            RecordContainerResolver.DomainNameColumn, RecordContainerResolver.IsDisabledColumn, RecordContainerResolver.AccessModeColumn,
            RecordContainerResolver.ApplicationIdColumn, "parentsystemuserid", "positionid",
        ];

        Lower(RecordColumnSets.SystemUserAccessColumns).Should().BeEquivalentTo(Lower(constants));
        InheritedAccessPermission.AccessColumns[RecordContainerResolver.SystemUserEntity]
            .Should().BeSameAs(RecordColumnSets.SystemUserAccessColumns);
    }

    [Fact]
    public void ThePins_MustFire_OnAMissingMember_AndOnAnUnstatedExtra()
    {
        var missing = () => AssertSuperset(new HashSet<string> { "sprk_parentdocument", "sprk_email" }, RecordColumnSets.DocumentLinkColumns, extras: ["sprk_email"]);
        var extra = () => AssertSuperset(
            new HashSet<string> { "sprk_parentdocument", "sprk_relatedcommunication", "sprk_email", "sprk_new" }, RecordColumnSets.DocumentLinkColumns,
            extras: ["sprk_email"]);
        var equal = () => AssertSuperset(
            new HashSet<string> { "sprk_parentdocument", "SPRK_RelatedCommunication", "sprk_email" }, RecordColumnSets.DocumentLinkColumns,
            extras: ["sprk_email"]);

        missing.Should().Throw<Exception>("a shared member the copy lost fails");
        extra.Should().Throw<Exception>("a member the copy gained fails");
        equal.Should().NotThrow("members match in any case");
    }

    private static void AssertSuperset(IEnumerable<string> copy, IEnumerable<string> shared, string[] extras)
    {
        var copied = Lower(copy);
        var sharedLower = Lower(shared);
        copied.Intersect(sharedLower).Should().BeEquivalentTo(sharedLower, "the copy names every member of its shared set");
        copied.Except(sharedLower).Order(StringComparer.Ordinal).Should().Equal(extras.Order(StringComparer.Ordinal),
            "the copy's extra members are exactly the stated ones");
    }

    private static HashSet<string> Lower(IEnumerable<string> columns) =>
        columns.Select(c => c.Trim().ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
}
