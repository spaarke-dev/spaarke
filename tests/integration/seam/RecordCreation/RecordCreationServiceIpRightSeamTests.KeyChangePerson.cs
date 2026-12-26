using FluentAssertions;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-ip-module-r1 "last changed by" (uac-r2's rulings, 2026-12-23): the application's create of a right names the checked requester
/// (<see cref="IpKeyChangePerson"/>), the server's own <c>WhoAmI</c> answer under their token, in the create itself; a request that names the person is
/// refused, and no other table's create carries the column.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    [Fact(DisplayName = "Key change person: the create of a right names the checked requester, and its family's create carries no such column")]
    public async Task CreateAsync_ARight_NamesTheRequester()
    {
        IpWorld();

        var outcome = await Service().CreateAsync(RightRequest(IpFilingType, "17/123,456"), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var (_, _, right) = _creates.Single(c => c.Table == IpFamilyInvariant.RightTable);
        Text(right, $"{IpKeyChangePerson.NavigationProperty}@odata.bind").Should().Be($"/systemusers({Caller:D})");
        _creates.Where(c => c.Table != IpFamilyInvariant.RightTable).SelectMany(c => c.Fields.Keys)
            .Should().NotContain(k => k.Contains("keychangeby", StringComparison.OrdinalIgnoreCase));
    }

    [Theory(DisplayName = "Key change person: a create whose body names the person is refused, and nothing is created")]
    [InlineData("sprk_KeyChangeById_bind")]
    [InlineData("sprk_keychangebyid")]
    public async Task CreateAsync_ARightNamingThePerson_IsRefused(string property)
    {
        IpWorld();
        var body = new Dictionary<string, object?>
        {
            ["sprk_name"] = "Widget",
            ["sprk_iptype"] = Patent,
            ["sprk_applicationnumber"] = "17/123,456",
            ["sprk_OfficeId_bind"] = $"/sprk_countryregion_refs({IpOffice:D})",
            ["sprk_FilingTypeId_bind"] = $"/sprk_ipfilingtype_refs({IpFilingType:D})",
            ["sprk_FamilyId_bind"] = $"/sprk_ipfamilies({IpExistingFamily:D})",
            [property] = $"/systemusers({Guid.NewGuid():D})",
        };

        var outcome = await Service().CreateAsync(WebApiRequest(IpFamilyInvariant.RightTable, body), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeFalse();
        outcome.Refusal!.Code.Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);
        _creates.Should().BeEmpty();
    }
}
