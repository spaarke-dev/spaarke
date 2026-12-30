using System.Text;
using System.Text.Json;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;

namespace Spaarke.Rules.Tests.Plans;

/// <summary>
/// spaarke-rules-engine-r1: plans written by the builds of tasks 405c, 405k, 405f, 405d and 405al are read here, with the hash
/// the writing build computed. An unknown kind or member is still refused.
/// </summary>
public sealed class StoredPlanFixtureTests
{
    public static TheoryData<string> Fixtures() => new(PlanFixtures.Names());

    [Theory(DisplayName = "A plan the writers' build stored is read, validates, keeps its bytes and has the hash that build computed")]
    [MemberData(nameof(Fixtures))]
    public void AStoredPlanIsRead_WithItsOwnHash(string name)
    {
        var plan = PlanFixtures.Plan(name);

        Assert.Equal(PlanFixtures.Hash(name), PlanJson.Hash(plan));
        Assert.Equal(PlanFixtures.Json(name), Encoding.UTF8.GetString(PlanJson.Canonical(plan)));
    }

    [Theory(DisplayName = "405f: a plan stored without standingDecision reads as null and is written back with the same bytes and hash")]
    [InlineData("405c-do-not-renew")]
    [InlineData("405k-do-not-renew")]
    public void AStoredPlanWithoutStandingDecision_KeepsItsBytes(string name)
    {
        Assert.DoesNotContain("standingDecision", PlanFixtures.Json(name), StringComparison.Ordinal);

        var plan = PlanFixtures.Plan(name);

        Assert.Null(Assert.Single(plan.Intents.OfType<RaiseRenewalIntent>()).StandingDecision);
        Assert.Equal(PlanFixtures.Json(name), Encoding.UTF8.GetString(PlanJson.Canonical(plan)));
        Assert.Equal(PlanFixtures.Hash(name), PlanJson.Hash(plan));
    }

    [Theory(DisplayName = "405f: each fixture of a standing decision holds its value")]
    [InlineData("405f-pay-auto", RenewalStandingDecision.PayAuto)]
    [InlineData("405f-do-not-renew", RenewalStandingDecision.DoNotRenew)]
    [InlineData("405f-paid-other-channel", RenewalStandingDecision.PaidOtherChannel)]
    [InlineData("405f-none", RenewalStandingDecision.None)]
    public void TheFixturesShowEachStandingDecision(string name, string value) =>
        Assert.Equal(value, Assert.Single(PlanFixtures.Plan(name).Intents.OfType<RaiseRenewalIntent>()).StandingDecision);

    [Fact(DisplayName = "Together the fixtures show the ten kinds, both alternatives and a Task created closed")]
    public void TheFixturesShowTheNewContent()
    {
        var plans = PlanFixtures.Names().Select(PlanFixtures.Plan).ToList();
        var tasks = plans.SelectMany(p => p.Intents).OfType<CreateTaskIntent>().ToList();

        Assert.Equal(
            [PlanDiagnosticKind.ScopeOff, PlanDiagnosticKind.Abandoned, PlanDiagnosticKind.SeriesComplete, PlanDiagnosticKind.OutsideRuleRange, PlanDiagnosticKind.RuleNotMatched,
                PlanDiagnosticKind.ReinstatementNotTrusted, PlanDiagnosticKind.ReinstatementDesignItems, PlanDiagnosticKind.FirstApplicationTypeNotCounted,
                PlanDiagnosticKind.RenewalPeriodPassedOver, PlanDiagnosticKind.LeftOutByPerson],
            plans.SelectMany(p => p.Diagnostics).Select(d => d.Kind).Distinct().Order());
        Assert.Contains(tasks, t => t.Alternative == PlanAlternative.DoNotPayRecord && t.ClosedOutcome == ContentCompletionOutcome.Abandoned);
        Assert.Contains(tasks, t => t.Alternative == PlanAlternative.OpenTasks && t.ClosedOutcome is null);
    }

    [Theory(DisplayName = "An unknown diagnostic kind, alternative or member is still refused")]
    [InlineData("405c-scope-off", "\"kind\":\"ScopeOff\"", "\"kind\":\"ScopeUnknown\"")]
    [InlineData("405c-scope-off", "\"kind\":\"ScopeOff\"", "\"kind\":\"scopeOff\"")]
    [InlineData("405c-do-not-renew", "\"alternative\":\"OpenTasks\"", "\"alternative\":\"Unknown\"")]
    [InlineData("405c-do-not-renew", "\"alternative\":\"OpenTasks\"", "\"unknownMember\":\"OpenTasks\"")]
    [InlineData("405c-do-not-renew", "\"closedOutcome\":\"Abandoned\"", "\"closedOutcome\":\"Unknown\"")]
    [InlineData("405f-none", "\"standingDecision\":\"NONE\"", "\"standingDecision\":\"ASK\"")]
    [InlineData("405f-pay-auto", "\"standingDecision\":\"PAY_AUTO\"", "\"standingDecision\":\"pay_auto\"")]
    [InlineData("405f-pay-auto", "\"standingDecision\":", "\"unknownDecision\":")]
    public void UnknownContentIsRefused(string name, string known, string unknown)
    {
        var json = PlanFixtures.Json(name);
        Assert.Contains(known, json, StringComparison.Ordinal);

        Assert.False(PlanJson.TryParse(json.Replace(known, unknown, StringComparison.Ordinal), out _, out var error));
        Assert.NotNull(error);
    }

    [Fact(DisplayName = "408b-2: a build that does not know LeftOutByPerson cannot read a plan that holds it: the whole plan is refused, not only the diagnostic")]
    public void AnOlderReader_RefusesAPlanWithLeftOutByPerson()
    {
        // The kinds as that build has them, read with the options every plan is read with.
        Assert.Equal(Enum.GetNames<PlanDiagnosticKind>().Except([nameof(PlanDiagnosticKind.LeftOutByPerson)]), Enum.GetNames<OlderKind>());
        Assert.Equal(OlderKind.RenewalPeriodPassedOver, JsonSerializer.Deserialize<OlderKind>("\"RenewalPeriodPassedOver\"", PlanJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<OlderKind>("\"LeftOutByPerson\"", PlanJson.Options));

        // One unknown kind and the reader gives no plan: a name this build does not know stands for the new one.
        var json = PlanFixtures.Json("408b2-left-out-by-person");
        Assert.True(PlanJson.TryParse(json, out _, out _));
        Assert.False(PlanJson.TryParse(json.Replace("LeftOutByPerson", "KindOfALaterBuild", StringComparison.Ordinal), out var plan, out var error));
        Assert.Null(plan);
        Assert.Equal("/diagnostics/0/kind", error!.Pointer);
    }

    private enum OlderKind
    {
        MissingFact,
        HitPolicyConflict,
        OutsideCalendarCoverage,
        ContentDefect,
        NotStarted,
        ScopeOff,
        Abandoned,
        SeriesComplete,
        OutsideRuleRange,
        RuleNotMatched,
        ReinstatementNotTrusted,
        ReinstatementDesignItems,
        FirstApplicationTypeNotCounted,
        RenewalPeriodPassedOver,
    }
}
