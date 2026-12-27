using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-ip-module-r1 DEF-40 (uac-r2, 2026-12-22): a stage that reaches a new right by a mapping rule is decided by the same create rules as one
/// the caller names, while <c>sprk_stageid</c> is under field security.
/// </summary>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    private static readonly Guid MappedStage = Guid.Parse("a0140000-0000-4000-8000-0000000000f1");
    private static readonly Guid RightsFamily = Guid.Parse("a0140000-0000-4000-8000-0000000000f2");

    /// <summary>A right naming its family, whose stage (code, lifecycle) is mapped from a matter that is not its filing parent.</summary>
    private Task<RecordCreationOutcome> CreateRightAtAMappedStage(string code, long lifecycle)
    {
        _world.WithIpOwnerTeams();
        _world.WithRecord(IpFamilyInvariant.FamilyTable, RightsFamily, Directory.ChildBu, isSecure: false, owningTeam: Directory.IpOwnerTeam);
        _stamps.Row(IpFamilyInvariant.FamilyTable, RightsFamily);
        _scripted.BusinessUnitOf[Caller] = Directory.ChildBu;
        _scripted.Depths["prvAppendToUser"] = "Local";
        var numbers = new IpNumberStore(); // what the reference number reads: the family's own number, and no numbered right yet
        numbers.AddRecord(new Entity(IpFamilyInvariant.FamilyTable, RightsFamily) { [IpReferenceNumberAllocator.NumberColumn] = "ACME-P2027-0099" });
        _sourceReader.Setup(e => e.RetrieveAsync(IpFamilyInvariant.FamilyTable, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(async (string t, Guid id, string[] columns, CancellationToken ct) => (await numbers.RecordAsync(t, id, columns, ct))!);
        _sourceReader.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken ct) => numbers.QueryAsync(q, ct));
        _scripted.Held.UnionWith(["prvCreatesprk_ipright", "prvAppendsprk_ipright", "prvAppendTosprk_ipstage_ref", "prvAppendToUser"]);
        _scripted.SecuredColumns.Add("sprk_stageid");
        _scripted.RowValues[MappedStage] = new Dictionary<string, object?>
        {
            ["sprk_code"] = code,
            ["sprk_iptype"] = 659490000L,
            ["sprk_lifecycle"] = lifecycle,
            ["sprk_st27state"] = 659490000,
            ["sprk_st27stage"] = 659490000,
        };
        _user.Columns[IpFamilyInvariant.RightTable] = new() { ["sprk_stageid"] = ("Lookup", true) };
        _sources[("sprk_matter", OrdinaryMatter)]["sprk_firststage"] = new EntityReference("sprk_ipstage_ref", MappedStage);
        Profile("sprk_matter", IpFamilyInvariant.RightTable, Rule("sprk_firststage", "sprk_stageid", Lookup));

        return Service().CreateAsync(
            Request(IpFamilyInvariant.RightTable, new Dictionary<string, object?>
            {
                ["sprk_name"] = "Widget",
                ["sprk_iptype"] = 659490000,
                ["sprk_FamilyId@odata.bind"] = $"/sprk_ipfamilies({RightsFamily:D})",
            }, mappingSource: ("sprk_matter", OrdinaryMatter)),
            AsCaller(), CancellationToken.None);
    }

    [Fact]
    public async Task CreateAsync_AMappedPlannedStage_WhileItsColumnIsSecured_IsWritten_WithItsLifecycle()
    {
        var outcome = await CreateRightAtAMappedStage("DRAFT", 659490000);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        StringOf(fields, "sprk_StageId@odata.bind").Should().Be($"/sprk_ipstage_refs({MappedStage:D})");
        fields["sprk_lifecycle"]!.ToString().Should().Be("659490000");
        fields.Should().NotContainKey("sprk_ApprovedByUserId@odata.bind");
        outcome.MappingWarnings.Should().BeEmpty();
    }

    [Theory]
    [InlineData("CLOSED", 659490003, IpErrorCodes.CloseWithoutReason)]
    [InlineData("FILED", 659490001, IpErrorCodes.FilingTypeRequired)]
    public async Task CreateAsync_AMappedClosingOrActiveStage_IsRefusedByTheRightsCreateRules_AndNothingIsWritten(string code, long lifecycle, string refusal)
    {
        var outcome = await CreateRightAtAMappedStage(code, lifecycle);

        outcome.Refusal!.Code.Should().Be(refusal);
        _creates.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateAsync_AMappedApprovedToFileStage_IsStampedWithTheActingUserAndToday()
    {
        var outcome = await CreateRightAtAMappedStage(IpStatusRules.ApprovedToFileStageCode, 659490000);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        StringOf(fields, "sprk_ApprovedByUserId@odata.bind").Should().Be($"/systemusers({Caller:D})");
        StringOf(fields, "sprk_approvedtofileon").Should()
            .Be(DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }
}
