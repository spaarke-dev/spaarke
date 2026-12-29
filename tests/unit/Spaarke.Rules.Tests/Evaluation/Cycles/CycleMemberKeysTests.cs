using Spaarke.Rules.Evaluation.Cycles;
using Xunit;

namespace Spaarke.Rules.Tests.Evaluation.Cycles;

/// <summary>Task 405c: the do-not-pay record's member key is recognised exactly, so no other Task of a period is ever taken for it.</summary>
public sealed class CycleMemberKeysTests
{
    [Theory]
    [InlineData("period:1/do-not-pay", true)]
    [InlineData("period:12/do-not-pay", true)]
    [InlineData("period:1/due", false)]
    [InlineData("period:1", false)]
    [InlineData("period:/do-not-pay", false)]
    [InlineData("period:-1/do-not-pay", false)]
    [InlineData("period: 1/do-not-pay", false)]
    [InlineData("period:x/do-not-pay", false)]
    [InlineData("period:1/do-not-pay/due", false)]
    [InlineData("PERIOD:1/do-not-pay", false)]
    [InlineData("/do-not-pay", false)]
    [InlineData("period:/do-not", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsDoNotPayRecord_IsExact(string? memberKey, bool expected) =>
        Assert.Equal(expected, CycleMemberKeys.IsDoNotPayRecord(memberKey));
}
