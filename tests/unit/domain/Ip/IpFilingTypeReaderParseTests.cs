using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 029f (uac-r2 pass 1, F3): a filing type whose treaty group or parent rule is not a known choice is a
/// reference-data fault, undecided (<c>null</c> / unreadable), never a rule that applies to everything. These pin the two
/// <c>Enum.IsDefined</c> guards in <see cref="IpFilingTypeReader.ParseFilingType"/>: removing either must fail a test.
/// </summary>
public class IpFilingTypeReaderParseTests
{
    private static readonly Guid FilingTypeId = Guid.Parse("a0290000-0000-4000-8000-0000000000e1");

    private static Entity FilingType(long treatyGroup, long parentRule) => new(IpNumbering.FilingTypeTable, FilingTypeId)
    {
        ["sprk_code"] = "US-PAT-APP",
        ["sprk_iptype"] = new OptionSetValue(659490000),
        ["sprk_treatygroup"] = new OptionSetValue((int)treatyGroup),
        ["sprk_parentrule"] = new OptionSetValue((int)parentRule),
    };

    [Fact]
    public void AKnownTreatyGroupAndParentRule_Parse()
    {
        var parsed = IpFilingTypeReader.ParseFilingType(FilingType((long)IpTreatyGroup.Madrid, (long)IpParentRule.Required));

        parsed.Should().NotBeNull();
        parsed!.TreatyGroup.Should().Be(IpTreatyGroup.Madrid);
        parsed.ParentRule.Should().Be(IpParentRule.Required);
    }

    [Fact]
    public void AnUnknownParentRule_IsUndecided()
    {
        IpFilingTypeReader.ParseFilingType(FilingType((long)IpTreatyGroup.Pct, 659499999)).Should().BeNull();
    }

    [Fact]
    public void AnUnknownTreatyGroup_IsUndecided()
    {
        IpFilingTypeReader.ParseFilingType(FilingType(659499999, (long)IpParentRule.None)).Should().BeNull();
    }

    [Fact]
    public async Task AFilingTypeWithAnUnknownParentRuleOrTreatyGroup_ReadsAsUnreadable_NotMissing()
    {
        foreach (var row in new[] { FilingType((long)IpTreatyGroup.Pct, 659499999), FilingType(659499999, (long)IpParentRule.None) })
        {
            var read = await IpFilingTypeReader.ReadFilingTypeAsync((_, _, _, _) => Task.FromResult<Entity?>(row), FilingTypeId, CancellationToken.None);

            read.State.Should().Be(IpRecordReadState.Unreadable);
        }
    }

    [Fact]
    public void AnUnknownParentRule_AmongSiblings_FailsTheWholeListClosed()
    {
        IpFilingTypeReader.ParseLiveFilingTypes([FilingType((long)IpTreatyGroup.Pct, (long)IpParentRule.None), FilingType((long)IpTreatyGroup.Pct, 659499999)])
            .Should().BeNull();
    }
}
