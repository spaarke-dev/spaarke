using System.Text;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Timeline;
using Xunit;
using Fixtures = Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;
using static Spaarke.Rules.Tests.Timeline.TimelineFixtures;

namespace Spaarke.Rules.Tests.Timeline;

/// <summary>
/// Task 408b-2: the projection and the Tasks a person left out when recording an Action. An expected milestone whose date is recorded is simulated on that date, with every rule of
/// its type, so its Tasks are projected; the choice of the recorded Action applies to them.
/// </summary>
public sealed class TimelineTaskChoiceTests
{
    private const string RuleKey = "US-PAT-GRANT-BLOCK";
    private const string Right = "5b1c2d3e-0000-4000-8000-0000000408b1";
    private const string Granted = "2027-01-15";
    private const string Grant = "a0000000-0000-4000-8000-0000000408b1";
    private const string SecondGrant = "a0000000-0000-4000-8000-0000000408b2";

    /// <summary>The non-final block's members, created by a grant.</summary>
    private static CompiledRule GrantBlock() => Fixtures.Compile(Fixtures.Variant(NonFinalJson(), RuleKey, rule =>
    {
        rule["slot"] = RuleKey;
        rule["match"]!["trigger"] = GrantedCode;
    }));

    private static TaskChoice Choice(string action = Grant, string right = Right, string member = "ssp", bool notCounted = false) => new(action,
    [
        new TaskChoiceEntry
        {
            RuleKey = RuleKey, RuleVersion = 1, BlockId = BlockKeys.BlockId(action, RuleKey, 1), MemberKey = member, RightId = right,
            SeenDueDate = Fixtures.Date("2027-04-15"), NotCounted = notCounted,
        },
    ]);

    private static TimelineProjection Project(IReadOnlyList<EvaluationAction> recorded, params TaskChoice[] choices)
    {
        var facts = With(Filed(), "asset.dates.grant", FactValue.OfDate(Fixtures.Date(Granted)));
        var context = Context(facts, [GrantBlock()], recorded);
        return TimelineProjector.Project(new ProjectionContext
        {
            Facts = context.Facts,
            Rules = context.Rules,
            Calendars = context.Calendars,
            Settings = context.Settings,
            AsOf = context.AsOf,
            CalendarKnownAt = context.CalendarKnownAt,
            Catalog = context.Catalog,
            RecordedActions = context.RecordedActions,
            TaskChoices = choices,
            RightId = Right,
        }, Settings("P2Y", 20, ExpectGrant()));
    }

    private static string Text(TimelineProjection projection) => Encoding.UTF8.GetString(TimelineJson.Canonical(projection));

    [Fact(DisplayName = "A left-out Task is no item; it is in LeftOut with its Action and entry, and the serialized projection does not name it")]
    public void LeftOut_IsNoItem()
    {
        var without = Project([RecordedGrant(Granted, Grant)]);
        Assert.Equal(4, without.Items.Count);
        Assert.Empty(without.LeftOut);

        var with = Project([RecordedGrant(Granted, Grant)], Choice());

        Assert.Equal(without.Items.Where(i => i.MemberKey != "ssp").Select(Row), Rows(with));
        var left = Assert.Single(with.LeftOut);
        Assert.Equal((Grant, "ssp", Fixtures.Date("2027-04-15")), (left.ActionId, left.Item.MemberKey, left.Item.Date));
        Assert.Equal("ssp", left.Entry.MemberKey);
        Assert.Equal(without.Diagnostics.Select(d => d.Message), with.Diagnostics.Select(d => d.Message));
        Assert.Equal(without.StepsTaken, with.StepsTaken);
        Assert.DoesNotContain("leftOut", Text(with), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"ssp\"", Text(with), StringComparison.Ordinal);
    }

    [Theory(DisplayName = "Any other choice changes no byte: of another Action, for another right, not counted, of an Action that is not recorded, of one of two Actions of the date")]
    [InlineData("another Action")]
    [InlineData("another right")]
    [InlineData("not counted")]
    [InlineData("not recorded")]
    [InlineData("two Actions, one choice")]
    [InlineData("another date")]
    public void OtherChoices_ChangeNothing(string which)
    {
        IReadOnlyList<EvaluationAction> recorded = which switch
        {
            "not recorded" => [],
            "two Actions, one choice" => [RecordedGrant(Granted, Grant), RecordedGrant(Granted, SecondGrant)],
            "another date" => [RecordedGrant("2027-01-14", Grant)],
            _ => [RecordedGrant(Granted, Grant)],
        };
        var choice = which switch
        {
            "another Action" => Choice(SecondGrant),
            "another right" => Choice(right: "5b1c2d3e-0000-4000-8000-0000000408b9"),
            "not counted" => Choice(notCounted: true),
            _ => Choice(),
        };

        var with = Project(recorded, choice);

        Assert.Equal(Text(Project(recorded)), Text(with));
        Assert.Empty(with.LeftOut);
    }

    [Fact(DisplayName = "Two Actions of the date that both left the Task out: it is left out")]
    public void BothActionsLeftItOut()
    {
        var with = Project([RecordedGrant(Granted, Grant), RecordedGrant(Granted, SecondGrant)], Choice(), Choice(SecondGrant));

        Assert.DoesNotContain(with.Items, i => i.MemberKey == "ssp");
        Assert.Equal(Grant, Assert.Single(with.LeftOut).ActionId);
    }

    [Fact(DisplayName = "A next step names only Tasks that are there: one that was left out is not in the open block, so no step lists it as open")]
    public void NextSteps_NameNoLeftOutTask()
    {
        var there = new OpenBlockMember { MemberKey = "bar", DueDate = Fixtures.Date("2027-05-31") };

        var steps = TimelineProjector.Project(Context(Filed(), [NonFinal()], openBlocks: [NonFinalBlock([there])]), Settings("P1Y", 10)).NextSteps;

        Assert.NotEmpty(steps);
        Assert.All(steps, step => Assert.Equal(["bar"], step.MemberKeys));
    }
}
