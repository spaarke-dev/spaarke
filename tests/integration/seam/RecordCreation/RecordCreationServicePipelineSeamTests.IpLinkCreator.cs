using FluentAssertions;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-ip-module-r1 task 037b (b3a; owner-approved column, uac-r2 ruling): a link a CALLER creates through the REAL
/// <see cref="RecordCreationService"/> records that caller in <c>sprk_createdbyperson</c>, through the existing task 146 c1-r1 path (step 9:
/// the owner decision's requester, stamped because <c>sprk_iprightlink</c> is a stamped child table). A PARTIAL of the pipeline seam fixture:
/// the same service, doubles and journal. The column is provenance only (uac-r2 condition c): <c>CreatorPersonProvenanceOnlyGuardTests</c>.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private static readonly Guid LinkFromRight = Guid.Parse("a037b3a0-0000-4000-8000-0000000000a1");
    private static readonly Guid LinkToRight = Guid.Parse("a037b3a0-0000-4000-8000-0000000000a2");
    private static readonly Guid LinkPriorityType = Guid.Parse("a037b3a0-0000-4000-8000-0000000000a3");

    /// <summary>The IP world plus two rights of the existing family and a priority link type that applies to a patent.</summary>
    private void IpLinkWorld()
    {
        IpWorld();
        foreach (var privilege in new[] { "prvCreatesprk_iprightlink", "prvAppendsprk_iprightlink", "prvAppendTosprk_ipright", "prvAppendTosprk_iplinktype_ref" })
            _scripted.Held.Add(privilege);
        foreach (var right in new[] { LinkFromRight, LinkToRight })
        {
            _world.WithRecord(IpFamilyInvariant.RightTable, right, Directory.ChildBu, isSecure: false, owningTeam: Directory.IpOwnerTeam);
            _scripted.RowValues[right] = new Dictionary<string, object?> { ["sprk_iptype"] = Patent };
            _stamps.Row(IpFamilyInvariant.RightTable, right,
                [(IpFamilyInvariant.StampColumn, IpFamilyInvariant.FamilyTable, IpExistingFamily), (IpFamilyInvariant.FamilyColumn, IpFamilyInvariant.FamilyTable, IpExistingFamily)]);
        }

        _scripted.RowValues[LinkPriorityType] = new Dictionary<string, object?> { ["sprk_code"] = "PRIORITY", ["sprk_applicablerighttypes"] = Patent.ToString() };
    }

    [Fact(DisplayName = "037b b3a: a caller-made link records the caller as its creator person (task 146 c1-r1 path), as provenance only")]
    public async Task CreateAsync_ACallersLink_RecordsTheCallerAsItsCreatorPerson()
    {
        IpLinkWorld();

        var outcome = await Service().CreateAsync(
            WebApiRequest(IpLinks.LinkTable, new Dictionary<string, object?>
            {
                ["sprk_name"] = "Priority claim",
                ["sprk_FromRightId_bind"] = $"/sprk_iprights({LinkFromRight:D})",
                ["sprk_ToRightId_bind"] = $"/sprk_iprights({LinkToRight:D})",
                ["sprk_LinkTypeId_bind"] = $"/sprk_iplinktype_refs({LinkPriorityType:D})",
                ["sprk_claimed"] = true,
            }),
            AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var (table, _, fields) = _creates.Should().ContainSingle().Subject;
        table.Should().Be(IpLinks.LinkTable);
        fields["sprk_CreatedByPerson@odata.bind"].Should().Be($"/systemusers({Caller:D})", "the caller who made the link");
        RecordCreatorPerson.IsStamped(IpLinks.LinkTable).Should().BeTrue();
        RecordCreatorPerson.IsTrustedForAccess(IpLinks.LinkTable).Should().BeFalse("provenance only (uac-r2 condition c)");
    }
}
