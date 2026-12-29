using System.Text.RegularExpressions;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Plans;
using Xunit;

namespace Spaarke.Rules.Tests.Evaluation.Cycles;

/// <summary>
/// Task 405ah (D1, D2): the two forms of a renewal period's member key, <c>period:{N}</c> and <c>period:{N}~{mark}</c>, written and read by one class. The mark is the id
/// of the closing the period was planned after.
/// </summary>
public sealed class MarkedMemberKeyTests
{
    private const string Mark = "4051ee00aaaa4000800000000000c105";

    /// <summary>The length of <c>sprk_memberkey</c> (scripts/rules/Deploy-RulesEventSchema.ps1).</summary>
    private const int ColumnLength = 200;

    public static TheoryData<string?, string, string> Forms() => new()
    {
        { null, "period:3", "period:3~" + Mark },
        { CycleMemberKeys.InstructionPart, "period:3/instruction", "period:3~" + Mark + "/instruction" },
        { CycleMemberKeys.DuePart, "period:3/due", "period:3~" + Mark + "/due" },
        { CycleMemberKeys.GracePart, "period:3/grace", "period:3~" + Mark + "/grace" },
        { CycleMemberKeys.DoNotPayPart, "period:3/do-not-pay", "period:3~" + Mark + "/do-not-pay" },
    };

    [Theory(DisplayName = "405ah: each key is written with a mark and without in its one form, and read back as the same period, mark and part")]
    [MemberData(nameof(Forms))]
    public void RoundTrip_AllSuffixes(string? part, string without, string with)
    {
        Assert.Equal(without, CycleMemberKeys.Of(3, part));
        Assert.Equal(with, CycleMemberKeys.Of(3, part, Mark));
        Assert.Equal(new CycleMemberKey(3, null, part), CycleMemberKeys.Read(without));
        Assert.Equal(new CycleMemberKey(3, Mark, part), CycleMemberKeys.Read(with));
    }

    [Theory(DisplayName = "405ah: both forms are the same period's, and only the do-not-pay key is a do-not-pay record")]
    [MemberData(nameof(Forms))]
    public void BothFormsAreRead(string? part, string without, string with)
    {
        foreach (var key in new[] { without, with })
        {
            Assert.Equal(3, CycleMemberKeys.Read(key)?.Period);
            Assert.Equal(part == "do-not-pay", CycleMemberKeys.IsDoNotPayRecord(key));
        }

        Assert.StartsWith(CycleMemberKeys.PeriodPrefix, with, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "405ah: a key without a mark is read as it always was")]
    [InlineData("period:0", 0)]
    [InlineData("period:07/due", 7)]
    [InlineData("period:12/due/x", 12)]
    [InlineData("period:3/", 3)]
    [InlineData("period:", null)]
    [InlineData("period:/due", null)]
    [InlineData("period:+3", null)]
    [InlineData("period: 3", null)]
    [InlineData("period:99999999999", null)]
    [InlineData("Period:3", null)]
    [InlineData("respond/final", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void WithoutAMark_AsBefore(string? key, int? period) => Assert.Equal(period, CycleMemberKeys.Read(key)?.Period);

    [Theory(DisplayName = "405ah: a mark that is not one is refused, by the writer and by the reader, and is never read as a key without a mark")]
    [InlineData("")]
    [InlineData("4051ee00aaaa4000800000000000c10")] // 31
    [InlineData("4051ee00aaaa4000800000000000c1055")] // 33
    [InlineData("4051EE00AAAA4000800000000000C105")]
    [InlineData("4051ee00aaaa4000800000000000c10g")]
    [InlineData("4051ee00-aaaa-4000-8000-00000000c105")]
    [InlineData("4051ee00aaaa4000800000000000c10 ")]
    [InlineData("~4051ee00aaaa4000800000000000c105")]
    [InlineData("4051ee00aaaa4000800000000000c105~4051ee00aaaa4000800000000000c105")]
    [InlineData("\uFF14051ee00aaaa4000800000000000c105")] // a digit that is not ASCII
    public void ABadMark_IsRefused(string mark)
    {
        Assert.Throws<ArgumentException>(() => CycleMemberKeys.Of(3, CycleMemberKeys.DuePart, mark));
        foreach (var part in new[] { "", "/due", "/grace", "/instruction", "/do-not-pay" })
            Assert.Null(CycleMemberKeys.Read("period:3~" + mark + part));

        Assert.False(CycleMemberKeys.IsDoNotPayRecord("period:3~" + mark + "/do-not-pay"));
    }

    [Theory(DisplayName = "405ah: a key with a mark has one spelling")]
    [InlineData("period:03~" + Mark + "/due")]
    [InlineData("period:~" + Mark + "/due")]
    [InlineData("period:x~" + Mark)]
    [InlineData("period:3 ~" + Mark)]
    [InlineData("period:3/due~" + Mark, "due~" + Mark)] // a mark behind the part is no mark
    public void AMarkedKey_HasOneSpelling(string key, string? part = null)
    {
        var read = CycleMemberKeys.Read(key);
        if (part is null)
            Assert.Null(read);
        else
            Assert.Equal(new CycleMemberKey(3, null, part), read);
    }

    [Fact(DisplayName = "405ah: the longest key with a mark fits the column, also for the largest number there is")]
    public void AMarkedKey_FitsTheColumn() =>
        Assert.InRange(CycleMemberKeys.Of(int.MaxValue, CycleMemberKeys.InstructionPart, Mark).Length, 1, ColumnLength);

    /// <summary>
    /// The reason for the build floor (D10): what a build before this one reads as a period's key, digits up to the slash, matches no key with a mark. Such a build would
    /// not see those Tasks as a period's.
    /// </summary>
    [Theory(DisplayName = "405ah: the reading without a mark matches every key without one and none with one")]
    [MemberData(nameof(Forms))]
    public void ThePatternWithoutAMark_DoesNotMatchAMarkedKey(string? part, string without, string with)
    {
        var before = new Regex("^period:[0-9]+(/|$)", RegexOptions.CultureInvariant);

        Assert.NotEqual("", part);
        Assert.Matches(before, without);
        Assert.DoesNotMatch(before, with);
    }

    [Fact(DisplayName = "405ah: a second closing gives a third key, and the three give three intent ids; the ids are the stored ones")]
    public void EachMark_GivesItsOwnIntentId()
    {
        const string action = "40900000-0000-4000-8000-000000000001", second = "4051ee00aaaa4000800000000000c106";

        string Id(string? mark) => IntentId.Compute(action, "US-PAT-MAINTENANCE", 1, IntentKind.CreateTask, CycleMemberKeys.Of(4, CycleMemberKeys.DuePart, mark));

        Assert.Equal("sha256:473d9b2c1db5308d83d5a82522da46c89f35d81a1064e7c01be0343b61b63e8c", Id(null));
        Assert.Equal("sha256:05e4bec329f2b78db9e3c98703704c15555b818a82525a67820898409d376d69", Id(Mark));
        Assert.Equal(3, new[] { Id(null), Id(Mark), Id(second) }.Distinct().Count());
    }
}
