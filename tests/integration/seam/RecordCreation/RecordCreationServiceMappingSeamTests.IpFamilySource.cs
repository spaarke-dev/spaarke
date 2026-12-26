using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-ip-module-r1 - an IP family as the mapping source of <c>POST /api/v1/child-records/sprk_ipright</c>, through the real route handler,
/// source check and create: the right takes the family's values for an internal user who may read the family. Everybody else, a secure family
/// and a Restricted one give it nothing, and the create says so once.
/// </summary>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    /// <summary>The route's create of a right under its family, named as the mapping source.</summary>
    private async Task<(IResult Result, CreatedRight Right)> RouteCreatesARight(
        string caller, Dictionary<string, object?>? family = null, string sourceTable = FamilyTable, Action? arrange = null)
    {
        var (request, right) = ARightUnderItsFamily(
            family ?? new() { ["sprk_title"] = "The family's" }, [Rule("sprk_title", "sprk_title", Text)]);
        arrange?.Invoke();
        var body = ((RecordCreationPayload.WebApi)request.Payload).Body.Deserialize<Dictionary<string, object?>>()!;
        var result = await RouteCreate(RightTable, body, sourceTable, RightsFamily.ToString("D"), caller);
        return (result, right);
    }

    private void NothingWasMapped(IResult result, CreatedRight right, string warning)
    {
        StatusOf(result).Should().Be(StatusCodes.Status201Created, DetailOf(result));
        right.Values.Should().BeEmpty();
        right.Record.Should().BeNull();
        WarningsOf(result).Should().ContainSingle().Which.Should().Be(warning);
    }

    [Fact]
    public async Task FamilySource_ForAnInternalUserWhoMayReadIt_IsMapped_AndItsValuesAreRecorded()
    {
        var (result, right) = await RouteCreatesARight(CallerVerdictServices.Internal);

        StatusOf(result).Should().Be(StatusCodes.Status201Created, DetailOf(result));
        right.Values["sprk_title"].Should().Be("The family's");
        right.Holds("sprk_title", "The family's").Should().BeTrue();
        WarningsOf(result).Should().BeEmpty();
        _probe.Asked.Should().Contain((CallerToken, "sprk_ipfamilies", RightsFamily));
    }

    [Theory]
    [InlineData(CallerVerdictServices.Internal)]
    [InlineData(CallerVerdictServices.FlaggedExternal)]
    [InlineData(CallerVerdictServices.LookupFailed)]
    public async Task FamilySource_WithoutReadOnTheFamily_MapsNothing_WithTheOneWarning(string caller)
    {
        var (result, right) = await RouteCreatesARight(caller, arrange: () => _readable.Remove(RightsFamily));

        NothingWasMapped(result, right, MappingSourceReadProbeWarning);
        _sourceReads.Should().NotContain(r => r.Table == FamilyTable);
    }

    [Theory]
    [MemberData(nameof(CallerVerdictServices.NotInternal), MemberType = typeof(CallerVerdictServices))]
    public async Task FamilySource_ForACallerNotKnownToBeInternal_MapsNothing_AsWithoutRead_AndTheFamilyIsNotRead(string caller)
    {
        var (result, right) = await RouteCreatesARight(caller);

        NothingWasMapped(result, right, MappingSourceReadProbeWarning);
        _sourceReads.Should().NotContain(r => r.Table == FamilyTable, "the application reads the family only after the caller is known");
        _callerRead.Paths.Should().BeEmpty();
    }

    [Fact]
    public async Task FamilySource_ThatIsSecure_GivesARightThatIsNot_Nothing()
    {
        var (result, right) = await RouteCreatesARight(
            CallerVerdictServices.Internal, new() { ["sprk_title"] = "The family's", ["sprk_issecure"] = true });

        NothingWasMapped(result, right, RecordCreationService.MappingSourceSecureStripped);
    }

    [Fact]
    public async Task FamilySource_WhoseSecureFlagIsEmpty_GivesARight_Nothing()
    {
        var (result, right) = await RouteCreatesARight(
            CallerVerdictServices.Internal, new() { ["sprk_title"] = "The family's", ["sprk_issecure"] = null });

        NothingWasMapped(result, right, RecordCreationService.MappingSourceSecureStripped);
    }

    [Fact]
    public async Task FamilySource_ThatIsRestricted_GivesARightThatIsNot_Nothing()
    {
        var (result, right) = await RouteCreatesARight(CallerVerdictServices.Internal, new()
        {
            ["sprk_title"] = "The family's",
            [InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted),
        });

        NothingWasMapped(result, right, RecordCreationService.MappingSourceRestrictedStripped);
    }

    [Fact]
    public async Task ARightAsTheSource_MapsNothing_AndIsNeverAskedAboutOrRead()
    {
        var basis = Guid.NewGuid();
        var (request, right) = ARightUnderItsFamily([], []);
        _sources[(RightTable, basis)] = new Entity(RightTable, basis) { ["sprk_title"] = "The other right's" };
        _readable.Add(basis);
        Profile(RightTable, RightTable, Rule("sprk_title", "sprk_title", Text));
        var body = ((RecordCreationPayload.WebApi)request.Payload).Body.Deserialize<Dictionary<string, object?>>()!;

        var result = await RouteCreate(RightTable, body, RightTable, basis.ToString("D"), CallerVerdictServices.Internal);

        NothingWasMapped(result, right, MappingSourceReadProbeWarning);
        _probe.Asked.Should().NotContain(a => a.Id == basis);
        _sourceReads.Should().NotContain(r => r.Id == basis);
    }

    /// <summary>A rule that names a right's value record: as its source, in a placeholder, or as its target.</summary>
    private static FieldMappingRuleEntity RuleNamingTheRecord(string shape) => shape switch
    {
        "copy" => Rule(" SPRK_FamilyValues ", "sprk_goodsnotes", Memo),
        "concat" => Expression("{sprk_title}{ sprk_familyvalues }", "sprk_goodsnotes", CreateTimeFieldMapping.MappingTypeConcat),
        "template" => Expression("Holds {sprk_familyvalues}", "sprk_goodsnotes", CreateTimeFieldMapping.MappingTypeTemplate),
        _ => Rule("sprk_goods", IpFamilyValues.Column, Memo),
    };

    [Theory]
    [InlineData("copy")]
    [InlineData("concat")]
    [InlineData("template")]
    [InlineData("target")]
    public async Task CreateAsync_ARuleThatNamesTheValueRecord_IsSkippedWithAWarning_AndTheOtherRulesAreApplied(string shape)
    {
        var named = RuleNamingTheRecord(shape);

        var (outcome, right) = await CreateRightUnderItsFamily(
            new() { ["sprk_title"] = "The family's", ["sprk_goods"] = "Bolts", [IpFamilyValues.Column] = "1;sprk_title:0123456789abcdef" },
            [Rule("sprk_title", "sprk_title", Text), named]);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        right.Values.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, object>("sprk_title", "The family's"));
        right.Record.Should().StartWith("1;sprk_title:").And.NotContain("goods").And.NotContain("0123456789abcdef");
        var warning = outcome.MappingWarnings.Should().ContainSingle().Subject;
        warning.Code.Should().Be(RecordCreationWarning.MappingRuleSkippedCode);
        warning.Column.Should().Be(named.TargetField);
        _sourceReads.Should().NotContain(r => r.Columns.Any(c => c.Contains("familyvalues", StringComparison.OrdinalIgnoreCase)));
    }

    private static string MappingSourceReadProbeWarning =>
        Sprk.Bff.Api.Services.Dataverse.FieldMapping.MappingSourceReadProbe.SourceUnavailableWarning;
}
