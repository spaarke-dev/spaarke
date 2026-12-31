using FluentAssertions;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>Task 405o: the pass key of a check pass, written and read.</summary>
public class RenewalCheckPassKeyTests
{
    private const string Fingerprint = "0123456789abcdef0123456789abcdef";

    [Theory(DisplayName = "405o: a pass key is written in its one form, fits the 48 characters of a pass key, and is read back with the same values")]
    [InlineData(1, 1, 1, "rnwchk1:p001:" + Fingerprint + ":1", 47)]
    [InlineData(9, 20, 9, "rnwchk9:p020:" + Fingerprint + ":9", 47)]
    [InlineData(10, 999, 2, "rnwchk10:p999:" + Fingerprint + ":2", 48)]
    [InlineData(99, 100, 3, "rnwchk99:p100:" + Fingerprint + ":3", 48)]
    public void AKey_IsWrittenAndRead(int planner, int period, int attempt, string text, int length)
    {
        var key = RenewalCheckPassKey.Of(planner, period, Fingerprint, attempt)!;

        key.ToString().Should().Be(text).And.HaveLength(length);
        RenewalCheckPassKey.TryParse(text).Should().Be(key);
        (key.Planner, key.Period, key.Fingerprint, key.Attempt).Should().Be((planner, period, Fingerprint, attempt));
    }

    [Theory(DisplayName = "405o: values that a pass key cannot hold give none; a period is never cut")]
    [InlineData(8, 1000, Fingerprint, 1)]
    [InlineData(8, 0, Fingerprint, 1)]
    [InlineData(8, -1, Fingerprint, 1)]
    [InlineData(0, 1, Fingerprint, 1)]
    [InlineData(100, 1, Fingerprint, 1)]
    [InlineData(8, 1, Fingerprint, 0)]
    [InlineData(8, 1, Fingerprint, 10)]
    [InlineData(8, 1, "0123456789abcdef0123456789abcde", 1)]
    [InlineData(8, 1, "0123456789ABCDEF0123456789ABCDEF", 1)]
    [InlineData(8, 1, "0123456789abcdef0123456789abcdef\n", 1)]
    public void ValuesThatDoNotFit_GiveNoKey(int planner, int period, string fingerprint, int attempt) =>
        RenewalCheckPassKey.Of(planner, period, fingerprint, attempt).Should().BeNull();

    [Theory(DisplayName = "405o: a text in any other form is no key of a check pass; one that starts as a key belongs to the check all the same")]
    [InlineData("rnwchk", true)]
    [InlineData("rnwchk:p001:" + Fingerprint + ":1", true)]
    [InlineData("rnwchk0:p001:" + Fingerprint + ":1", true)]
    [InlineData("rnwchk08:p001:" + Fingerprint + ":1", true)]
    [InlineData("rnwchk100:p001:" + Fingerprint + ":1", true)]
    [InlineData("rnwchk8:p000:" + Fingerprint + ":1", true)]
    [InlineData("rnwchk8:p01:" + Fingerprint + ":1", true)]
    [InlineData("rnwchk8:p0001:" + Fingerprint + ":1", true)]
    [InlineData("rnwchk8:001:" + Fingerprint + ":1", true)]
    [InlineData("rnwchk8:p001:" + Fingerprint + ":0", true)]
    [InlineData("rnwchk8:p001:" + Fingerprint + ":10", true)]
    [InlineData("rnwchk8:p001:" + Fingerprint, true)]
    [InlineData("rnwchk8:p001:0123456789ABCDEF0123456789abcdef:1", true)]
    [InlineData("rnwchk8:P001:" + Fingerprint + ":1", true)]
    [InlineData("rnwchk8:p001:0123456789abcdef0123456789abcdeg:1", true)]
    [InlineData("rnwchk8:p001:0123456789abcdef0123456789abcde:1", true)]
    [InlineData("rnwchk8:p001:" + Fingerprint + "0:1", true)]
    [InlineData("rnwchk8:p001:" + Fingerprint + ":1\n", true)]
    [InlineData("rnwchk\u0661:p001:" + Fingerprint + ":1", true)]
    [InlineData(" rnwchk8:p001:" + Fingerprint + ":1", false)]
    [InlineData("RNWCHK8:p001:" + Fingerprint + ":1", false)]
    [InlineData("default", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void AnotherText_IsNoKey(string? text, bool claimed)
    {
        RenewalCheckPassKey.TryParse(text).Should().BeNull();
        RenewalCheckPassKey.IsClaimedBy(text).Should().Be(claimed);
    }
}
