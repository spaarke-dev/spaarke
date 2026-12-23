using FluentAssertions;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-ip-module-r1 DEF-40 (c): <c>sprk_ipright.sprk_closedreasonid</c> is the stage change's alone (<see cref="IpStageChange"/>), so it is
/// mapping-protected (<see cref="RecordTableRule.MappingProtectedColumns"/>): a create-time rule aimed at it is skipped and a post-mapping default is
/// an argument error. The same two seams as the submission's previous sequence; how a rule aimed at a protected column is skipped with its warning is
/// the shared behaviour the AP export claim's tests pin end to end.
/// </summary>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    [Fact(DisplayName = "DEF-40 (c): a post-mapping default aimed at a right's closed reason is an argument error (mapping never writes it)")]
    public async Task PostMappingDefault_TheRightsClosedReason_IsAnArgumentError()
    {
        var act = () => Service().CreateAsync(
            Request("sprk_ipright", new Dictionary<string, object?> { ["sprk_name"] = "Widget" }, mapping: true) with
            {
                PostMappingDefaults = new Dictionary<string, object?> { [IpStatusRules.ClosedReasonColumn] = Guid.NewGuid() },
            },
            AsCaller(), CancellationToken.None);

        (await act.Should().ThrowAsync<ArgumentException>()).Which.Message.Should()
            .Contain(IpStatusRules.ClosedReasonColumn).And.Contain("field mapping never writes it");
        _creates.Should().BeEmpty();
    }

    [Fact(DisplayName = "DEF-40 (c): the right protects its closed reason from mapping; its title stays mappable")]
    public void ProtectedFromMapping_TheClosedReason_IsOnTheRight()
    {
        var skipped = RecordCreationService.ProtectedFromMapping("sprk_ipright", RecordTableRules.Get("sprk_ipright"), null);

        skipped.Should().Contain(IpStatusRules.ClosedReasonColumn);
        skipped.Should().NotContain("sprk_name", "an ordinary column stays mappable");
    }
}
