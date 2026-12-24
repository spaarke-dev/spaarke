using FluentAssertions;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Ai.Membership;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Membership;

/// <summary>
/// data-onboarding task 015 slice 4d-4 (uac-r2's conditions 4.1 and 4.2): the data of
/// <see cref="MembershipOptionsDefaults.CanonicalAccessConferringRegistry"/> is <see cref="RecordColumnSets.AccessConferringColumns"/>.
/// The expected values are written out here, never read from either list. An edit goes to uac-r2, who owns the registry.
/// </summary>
/// <remarks>Pure data: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class AccessConferringRegistryPinTests
{
    private const string C = "Contact";
    private const string O = "Organization";

    private static readonly (string Table, (string Column, string IdentityType)[] Columns)[] Expected =
    [
        ("sprk_matter",
        [
            ("sprk_assignedattorney1", C), ("sprk_assignedattorney2", C), ("sprk_assignedparalegal1", C), ("sprk_assignedparalegal2", C),
            ("sprk_assignedtoexternal", C), ("sprk_assignedtointernal", C), ("sprk_assignedlawfirm1", O), ("sprk_assignedlawfirm2", O),
        ]),
        ("sprk_project",
        [
            ("sprk_assignedattorney1", C), ("sprk_assignedattorney2", C), ("sprk_assignedparalegal1", C), ("sprk_assignedparalegal2", C),
            ("sprk_assignedtoexternal", C), ("sprk_assignedtointernal", C), ("sprk_assignedlawfirm1", O), ("sprk_assignedlawfirm2", O),
        ]),
        ("sprk_workassignment",
        [
            ("sprk_assignedattorney1", C), ("sprk_assignedattorney2", C), ("sprk_assignedlawfirmattorney1", C),
            ("sprk_assignedparalegal1", C), ("sprk_assignedparalegal2", C), ("sprk_assignedto", C),
            ("sprk_assignedtoexternal", C), ("sprk_assignedtointernal", C), ("sprk_assignedlawfirm1", O), ("sprk_assignedlawfirm2", O),
        ]),
        ("sprk_event",
        [
            ("sprk_assignedattorney1", C), ("sprk_assignedattorney2", C), ("sprk_assignedparalegal1", C), ("sprk_assignedparalegal2", C),
            ("sprk_assignedto", C), ("sprk_assignedto1", C), ("sprk_assignedto2", C),
            ("sprk_assignedtoexternal", C), ("sprk_assignedtointernal", C), ("sprk_assignedlawfirm1", O), ("sprk_assignedlawfirm2", O),
        ]),
        ("sprk_todo", [("sprk_assignedto", C)]),
        ("sprk_analysis",
        [
            ("sprk_assignedattorney1", C), ("sprk_assignedattorney2", C), ("sprk_assignedparalegal1", C), ("sprk_assignedparalegal2", C),
        ]),
    ];

    [Fact]
    public void TheRegistry_HoldsExactlyTheseTablesColumnsAndIdentityTypes_InThisOrder()
    {
        var registry = MembershipOptionsDefaults.CanonicalAccessConferringRegistry;

        registry.Keys.Should().Equal(Expected.Select(e => e.Table));
        foreach (var (table, columns) in Expected)
            registry[table].Select(c => (c.Field, c.IdentityType)).Should().Equal(columns, table);
    }

    [Fact]
    public void TheRegistry_IsOneObject_ReadByTableInAnyCase()
    {
        var registry = MembershipOptionsDefaults.CanonicalAccessConferringRegistry;

        MembershipOptionsDefaults.CanonicalAccessConferringRegistry.Should().BeSameAs(registry);
        registry["SPRK_Event"].Should().BeSameAs(registry["sprk_event"]);
        MembershipOptionsDefaults.CanonicalAccessConferringRegistry["sprk_event"][0].Should().BeSameAs(registry["sprk_event"][0]);
    }
}
