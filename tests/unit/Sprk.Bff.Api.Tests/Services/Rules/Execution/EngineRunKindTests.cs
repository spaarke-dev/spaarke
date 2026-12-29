using FluentAssertions;
using Sprk.Bff.Api.Services.Rules.Execution;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution;

/// <summary>The numbers of <see cref="EngineRunKind"/>.</summary>
public sealed class EngineRunKindTests
{
    [Fact(DisplayName = "405an: no two kinds of engine run have the same number, so a route of one kind is never taken for another")]
    public void EveryKind_HasItsOwnNumber()
    {
        // One entry per name, also when two names have one number.
        var numbers = Enum.GetNames<EngineRunKind>().ToDictionary(name => name, name => (int)Enum.Parse<EngineRunKind>(name));

        numbers.Values.Should().OnlyHaveUniqueItems();
        (numbers[nameof(EngineRunKind.Intake)], numbers[nameof(EngineRunKind.ActionDeleted)]).Should().Be((11, 12));
    }
}
