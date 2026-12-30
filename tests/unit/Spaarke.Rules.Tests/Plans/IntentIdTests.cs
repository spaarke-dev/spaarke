using Spaarke.Rules.Canonical;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Tests.Canonical;
using Xunit;

namespace Spaarke.Rules.Tests.Plans;

/// <summary>
/// The intent id is the executor's idempotency key (FR-03, FR-17): the same inputs give the same id every time, and different
/// inputs never share one. It uses no timestamp and no new GUID.
/// </summary>
public class IntentIdTests
{
    private const string Action = "action-0001";
    private const string Rule = "US-PAT-OA-NONFINAL";

    // The id for (action-0001, US-PAT-OA-NONFINAL, 7, CreateTask, ssp): the SHA-256 of the canonical text
    //   {"kind":"CreateTask","memberKey":"ssp","ruleKey":"US-PAT-OA-NONFINAL","ruleVersion":7,"scheme":"spaarke.rules.intent-id/1","sourceAction":"action-0001"}
    // (checked independently with sha256sum). A literal, so the formula cannot change unnoticed:
    // a changed id would orphan every claim the executor has taken. If this test fails because the formula was changed on
    // purpose, that is a migration of stored claims (task 402), not a test to update.
    private const string GoldenId = "sha256:8d5c981a07f2ca8c283dbfead91bf1c02217b0528517e63f3625c68807391a87";

    [Fact(DisplayName = "FR-03: the same inputs give the same intent id across two fresh calls and two fresh rule references")]
    public void TheSameInputsGiveTheSameId()
    {
        var first = IntentId.Compute(Action, PlanSamples.Rule(), IntentKind.CreateTask, "ssp");
        var second = IntentId.Compute(new string(Action.AsSpan()), PlanSamples.Rule(), IntentKind.CreateTask, string.Concat("s", "sp"));

        Assert.Equal(first, second);
        Assert.Equal(first, IntentId.Compute(Action, Rule, 7, IntentKind.CreateTask, "ssp"));
    }

    [Fact(DisplayName = "FR-03: two threads computing the same id agree")]
    public void TwoThreadsAgree()
    {
        var results = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => IntentId.Compute(Action, Rule, 7, IntentKind.CreateTask, "ssp")))
            .Select(t => t.GetAwaiter().GetResult())
            .Distinct()
            .ToList();

        Assert.Single(results);
    }

    [Fact(DisplayName = "FR-03: the id is a fixed literal for fixed inputs (no timestamp, no GUID)")]
    public void TheIdIsAFixedLiteral()
    {
        Assert.Equal(GoldenId, IntentId.Compute(Action, Rule, 7, IntentKind.CreateTask, "ssp"));
    }

    [Theory(DisplayName = "FR-03: the id does not depend on the thread culture")]
    [InlineData("tr-TR")]
    [InlineData("ar-SA")]
    [InlineData("th-TH")]
    [InlineData("fr-FR")]
    public void TheIdIgnoresTheCulture(string culture)
    {
        var id = CultureScope.Run(culture, () => IntentId.Compute(Action, Rule, 7, IntentKind.CreateTask, "ssp"));

        Assert.Equal(GoldenId, id);
    }

    [Fact(DisplayName = "FR-03: the id is the stamp shape: sha256: and 64 lowercase hex digits, 71 characters")]
    public void TheIdHasTheStampShape()
    {
        var id = IntentId.Compute(Action, Rule, 7, IntentKind.CreateTask, "ssp");

        Assert.True(ContentHash.IsWellFormed(id));
        Assert.Equal(71, id.Length);
    }

    [Theory(DisplayName = "FR-03: different member keys give different ids")]
    [InlineData("ext1")]
    [InlineData("ext2")]
    [InlineData("bar")]
    [InlineData("SSP")]
    [InlineData("ssp ")]
    [InlineData(" ssp")]
    [InlineData("ssp/")]
    public void DifferentMemberKeysGiveDifferentIds(string other)
    {
        Assert.NotEqual(
            IntentId.Compute(Action, Rule, 7, IntentKind.CreateTask, "ssp"),
            IntentId.Compute(Action, Rule, 7, IntentKind.CreateTask, other));
    }

    [Fact(DisplayName = "FR-03: a different source Action, rule key, version or kind gives a different id")]
    public void EveryComponentChangesTheId()
    {
        var baseline = IntentId.Compute(Action, Rule, 7, IntentKind.CreateTask, "ssp");

        Assert.NotEqual(baseline, IntentId.Compute("action-0002", Rule, 7, IntentKind.CreateTask, "ssp"));
        Assert.NotEqual(baseline, IntentId.Compute(Action, "US-PAT-OA-FINAL", 7, IntentKind.CreateTask, "ssp"));
        Assert.NotEqual(baseline, IntentId.Compute(Action, Rule, 8, IntentKind.CreateTask, "ssp"));
        Assert.NotEqual(baseline, IntentId.Compute(Action, Rule, 7, IntentKind.Notify, "ssp"));
    }

    [Fact(DisplayName = "FR-03: the same member key under every kind gives nine different ids")]
    public void EveryKindGivesItsOwnId()
    {
        var ids = Enum.GetValues<IntentKind>().Select(k => IntentId.Compute(Action, Rule, 7, k, "ssp")).ToList();

        Assert.Equal(9, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact(DisplayName = "FR-03: components cannot be shifted into each other (the hash input is structured, not concatenated)")]
    public void ComponentsDoNotBleedIntoEachOther()
    {
        Assert.NotEqual(
            IntentId.Compute("a", "bc", 1, IntentKind.Notify, "d"),
            IntentId.Compute("ab", "c", 1, IntentKind.Notify, "d"));
        Assert.NotEqual(
            IntentId.Compute("a", "b", 1, IntentKind.Notify, "cd"),
            IntentId.Compute("a", "bc", 1, IntentKind.Notify, "d"));
    }

    [Fact(DisplayName = "FR-03: text that needs JSON escaping is hashed as given, and stays distinct")]
    public void EscapedTextStaysDistinct()
    {
        Assert.NotEqual(
            IntentId.Compute(Action, "rule\"a", 1, IntentKind.Notify, "m"),
            IntentId.Compute(Action, "rule\\\"a", 1, IntentKind.Notify, "m"));
        Assert.NotEqual(
            IntentId.Compute(Action, "r", 1, IntentKind.Notify, "café"),
            IntentId.Compute(Action, "r", 1, IntentKind.Notify, "café"));
    }

    [Theory(DisplayName = "Negative: a blank text, a version below 1 or an unknown kind is refused")]
    [InlineData("", "r", 1, 0, "m")]
    [InlineData("  ", "r", 1, 0, "m")]
    [InlineData("a", "", 1, 0, "m")]
    [InlineData("a", "r", 1, 0, "")]
    [InlineData("a", "r", 1, 0, " ")]
    [InlineData("a", "r", 0, 0, "m")]
    [InlineData("a", "r", -3, 0, "m")]
    [InlineData("a", "r", 1, 99, "m")]
    public void BadInputsAreRefused(string action, string rule, int version, int kind, string member)
    {
        Assert.ThrowsAny<ArgumentException>(() => IntentId.Compute(action, rule, version, (IntentKind)kind, member));
    }

    [Fact(DisplayName = "Negative: a null text is refused")]
    public void NullIsRefused()
    {
        Assert.Throws<ArgumentNullException>(() => IntentId.Compute(null!, Rule, 1, IntentKind.Notify, "m"));
        Assert.Throws<ArgumentNullException>(() => IntentId.Compute(Action, null!, 1, IntentKind.Notify, "m"));
        Assert.Throws<ArgumentNullException>(() => IntentId.Compute(Action, Rule, 1, IntentKind.Notify, null!));
        Assert.Throws<ArgumentNullException>(() => IntentId.Compute(Action, null!, IntentKind.Notify, "m"));
    }

    [Fact(DisplayName = "Negative: a lone surrogate has no stable bytes and is refused")]
    public void ALoneSurrogateIsRefused()
    {
        Assert.Throws<ArgumentException>(() => IntentId.Compute(Action, Rule, 1, IntentKind.Notify, "m\ud800"));
    }
}
