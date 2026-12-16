using System.Collections.Frozen;
using FluentAssertions;
using Spaarke.Dataverse.FieldMapping;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping;

/// <summary>
/// The columns a mapping rule may never write (<see cref="CreateTimeFieldMapping.RegardingPairAndResolverColumns"/>), pinned
/// as the mapping core moved from the BFF to <c>Spaarke.Dataverse</c> (data-onboarding task 015 step 2).
/// </summary>
/// <remarks>
/// Edits go to field-mapping-r1. The pair's two names are also pinned equal to the BFF's <c>SecureRootInheritance</c> constants
/// (uac-r2's) in <c>RecordColumnSetsTests</c>. Pure data, no I/O: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).
/// </remarks>
public class CreateTimeFieldMappingRefusedColumnsTests
{
    [Fact(DisplayName = "Task 015 step 2 (field-mapping-r1 owns): RegardingPairAndResolverColumns holds exactly the pre-move members, frozen and case-insensitive")]
    public void RegardingPairAndResolverColumns_Snapshot()
    {
        var set = CreateTimeFieldMapping.RegardingPairAndResolverColumns;

        set.Should().BeAssignableTo<FrozenSet<string>>("a set no caller can add to at run time");
        ((FrozenSet<string>)set).Comparer.Should().BeSameAs(StringComparer.OrdinalIgnoreCase, "the pre-move HashSet was OrdinalIgnoreCase");
        set.Should().BeEquivalentTo(
            "sprk_regardingrecordid",
            "sprk_regardingrecordtype",
            "sprk_regardingrecordname",
            "sprk_regardingrecordurl",
            "sprk_regardingrecordnumber");
        set.Count.Should().Be(5, "no duplicate or extra member");
        foreach (var column in set.ToArray())
            set.Contains(column.ToUpperInvariant()).Should().BeTrue($"{column} matches in any case");
    }
}
