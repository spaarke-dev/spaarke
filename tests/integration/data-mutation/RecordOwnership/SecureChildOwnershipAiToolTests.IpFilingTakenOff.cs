using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.Domain.Dataverse;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// spaarke-ip-module-r1 (uac-r2 2026-12-25, rule 6): the re-file core (<see cref="OwnedChildWrite.RefileAsync"/>) taking a Direct message
/// off an IP right or an IP family. The two lookups file under an ownership parent, so a clear of one is a parent change like a matter's:
/// the last one returns the message to the Direct team, one beside a matter leaves it filed, and an unconfirmed Direct team refuses it.
/// </summary>
public sealed partial class SecureChildOwnershipAiToolTests
{
    private static readonly Guid IpFilingRecord = Guid.Parse("d1d1d1d1-0054-4054-8054-0000000003e1");

    [Theory(DisplayName = "Rule 6: the re-file core clearing the IP lookup of a Direct message returns it to the Direct team, its participants granted")]
    [InlineData("sprk_regardingipright", "sprk_ipright")]
    [InlineData("sprk_regardingipfamily", "sprk_ipfamily")]
    public async Task RefileCore_ClearingTheIpLookupOfADirectMessage_ReturnsItToTheDirectTeam(string column, string table)
    {
        MessageFiledUnderAnIpRecord(column, table);
        var lookup = new DirectMessageOwnerTeamDouble().WithDirectTeam(DirectUnfileTeam).Lookup();
        var calls = new List<string>();

        var outcome = await ClearFiling(column, lookup, calls);

        outcome.Written.Should().BeTrue((outcome.OwnerRefusal ?? outcome.Forbidden)?.Reason);
        outcome.ParentsUnchanged.Should().BeFalse("what the message is filed under changed");
        _user.Patches.Should().ContainSingle();
        calls.Should().Equal("grant", "assign sprk_communication", "grant");
        var row = _world.Row("sprk_communication", DirectUnfileMessage);
        row.GetAttributeValue<EntityReference>(column).Should().BeNull();
        row.GetAttributeValue<EntityReference>("owningteam")?.Id.Should().Be(DirectUnfileTeam);
    }

    [Theory(DisplayName = "Rule 6: the re-file core clearing the IP lookup of a message that is also filed under a matter leaves it with its record's team")]
    [InlineData("sprk_regardingipright", "sprk_ipright")]
    [InlineData("sprk_regardingipfamily", "sprk_ipfamily")]
    public async Task RefileCore_ClearingTheIpLookupBesideAMatter_IsNotAnUnfile(string column, string table)
    {
        MessageFiledUnderAnIpRecord(column, table);
        _world.Write("sprk_communication", DirectUnfileMessage, new Dictionary<string, object?>
        {
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", OrdinaryMatter),
        });
        var lookup = new DirectMessageOwnerTeamDouble().WithDirectTeam(DirectUnfileTeam).Lookup();
        var calls = new List<string>();

        var outcome = await ClearFiling(column, lookup, calls);

        outcome.Written.Should().BeTrue((outcome.OwnerRefusal ?? outcome.Forbidden)?.Reason);
        calls.Should().BeEmpty("it is still filed: no participant grant and no Direct team");
        _world.Row("sprk_communication", DirectUnfileMessage).GetAttributeValue<EntityReference>("owningteam")?.Id
            .Should().Be(Directory.ChildTeam);
    }

    [Theory(DisplayName = "Rule 6: the re-file core refuses to clear the last IP lookup of a Direct message while the Direct team cannot be confirmed; nothing is written")]
    [InlineData("sprk_regardingipright", "sprk_ipright")]
    [InlineData("sprk_regardingipfamily", "sprk_ipfamily")]
    public async Task RefileCore_ClearingTheIpLookup_WithNoUsableDirectTeam_IsRefused(string column, string table)
    {
        MessageFiledUnderAnIpRecord(column, table);
        var calls = new List<string>();

        var outcome = await ClearFiling(
            column, DirectMessageOwnerStepTests.PartiallyConfigured(DirectMessageOwnerTeam.OwnerTeamNameConfigKey), calls);

        outcome.Written.Should().BeFalse();
        outcome.OwnerRefusal!.RefusalCode.Should().Be(RecordOwnerRefusal.DirectTeamUnusable);
        _user.Patches.Should().BeEmpty();
        calls.Should().BeEmpty();
        _world.Row("sprk_communication", DirectUnfileMessage).GetAttributeValue<EntityReference>(column)?.Id.Should().Be(IpFilingRecord);
    }

    private void MessageFiledUnderAnIpRecord(string column, string table)
    {
        _world.WithUnfiledDirectMessage(Directory.ChildBu, Directory.ChildTeam)
            .WithRecord(table, IpFilingRecord, Directory.ChildBu, isSecure: false, owningTeam: Directory.ChildTeam);
        _world.Write("sprk_communication", DirectUnfileMessage, new Dictionary<string, object?>
        {
            [column] = new EntityReference(table, IpFilingRecord),
        });
    }

    private Task<OwnedChildWrite.RefileOutcome> ClearFiling(string column, DirectMessageOwnerTeam lookup, List<string> calls) =>
        OwnedChildWrite.RefileAsync(
            _user, _world.Resolver(directMessageOwnerTeam: lookup), "sprk_communication", DirectUnfileMessage, "sprk_communications",
            "sprk_communicationid",
            new DataverseWriteItemMapper.MappedItem($$"""{"{{column}}":null}""", [column]) { ClearedColumns = [column] },
            callerObjectId: null, CancellationToken.None, appOnlyEntities: GuardReaderOverTheWorld(),
            directOwner: DirectUnfileStep(lookup, new List<Guid>(), calls));
}
