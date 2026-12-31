using FluentAssertions;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>spaarke-ip-module-r1: a right's priority claim is what a person or an import states about the right, so a mapping rule never fills it:
/// it is mapping-protected on the right. The create takes the one the caller names; the generic update refuses it already (fixed after create).</summary>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    [Theory(DisplayName = "IP priority claim: a create-time rule aimed at it fills nothing and gives the warning; the caller's own is kept, and another column is filled")]
    [InlineData(null)]
    [InlineData(100000000)]
    public async Task CreateAsync_ARuleAimedAtThePriorityClaim_FillsNothing_AndTheCallersOwnIsKept(int? callers)
    {
        var (request, _) = ARightUnderItsFamily(
            new() { ["sprk_title"] = "From the family" },
            [Rule(null, IpKeyFieldChange.PriorityClaimColumn, OptionSet, Default, "100000001"), Rule("sprk_title", "sprk_title", Text)],
            callers is null ? null : new() { [IpKeyFieldChange.PriorityClaimColumn] = callers });
        _user.Columns["sprk_ipright"][IpKeyFieldChange.PriorityClaimColumn] = ("Picklist", true);

        var outcome = await Service().CreateAsync(request, AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields.ToDictionary(f => f.Key, f => (object?)f.Value);
        if (callers is null)
            fields.Should().NotContainKey(IpKeyFieldChange.PriorityClaimColumn);
        else
            fields[IpKeyFieldChange.PriorityClaimColumn]!.ToString().Should().Be("100000000");
        StringOf(fields, "sprk_title").Should().Be("From the family");
        outcome.MappingWarnings.Should().ContainSingle(w =>
            w.Code == RecordCreationWarning.MappingRuleSkippedCode && w.Detail.Contains(IpKeyFieldChange.PriorityClaimColumn));
    }
}
