using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Onboarding.Job.Stages.Validate;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>The numbers that the person who approves has to have seen. A number that is renamed or left out fails here.</summary>
public class ApproverLinesTests
{
    private static JsonObject Json(string text) => JsonNode.Parse(text)!.AsObject();

    [Fact]
    public void EveryLine_ComesFromItsSection_OnItsOwn()
    {
        var sections = new Dictionary<string, JsonObject>
        {
            ["owners"] = Json("""
                {"tables":{"sprk_event":{"teams":{"t1":100},"decidedAtLoad":2,"severalParents":3,"filedInSecondPass":4,
                "underBatchParent":{"teams":{"t1":5,"t2":6},"fallback":{},"refused":{},"secure":7,"undecided":0,"decidedAtLoad":1}},"contact":{"state":"not asked"}}}
                """),
            ["people"] = Json("""
                {"tables":{"sprk_event":{"columns":{"sprk_assignedto":{"rows":50,"otherContacts":8,"otherTables":9,"externalAccessNotKnown":10},
                "sprk_owner1":{"rows":50,"otherContacts":0,"otherTables":1,"externalAccessNotKnown":0}}},"contact":{"columns":"not known"}}}
                """),
            ["invariants"] = Json("""{"tables":{"sprk_event":{"rowsDecidedAtLoad":11,"decidedAtLoad":[]}}}"""),
            ["dedupe"] = Json("""{"confirmedByTable":{"sprk_event":12}}"""),
        };

        var lines = ApproverLines.Of(sections, ["contact", "sprk_event"]);

        lines["sprk_event"]!.ToJsonString().Should().Be(
            """{"otherContacts":{"sprk_assignedto":8,"sprk_owner1":0},"otherTables":{"sprk_assignedto":9,"sprk_owner1":1}"""
            + ""","externalAccessNotKnown":{"sprk_assignedto":10,"sprk_owner1":0},"decidedAtLoad":2,"rulesDecidedAtLoad":11,"underBatchParent":19"""
            + ""","severalParents":3,"filedInSecondPass":4,"confirmedMatches":12}""");
        lines["contact"]!.ToJsonString().Should().Be(
            """{"otherContacts":null,"otherTables":null,"externalAccessNotKnown":null,"decidedAtLoad":null,"rulesDecidedAtLoad":null"""
            + ""","underBatchParent":null,"severalParents":null,"filedInSecondPass":null,"confirmedMatches":0}""", "null is not zero");
    }

    [Fact]
    public async Task TheChecksOfARun_GiveEveryLine()
    {
        using var sample = await ValidateSample.MappedAsync();
        await sample.ValidateAsync();

        var line = sample.Report()!.Value.Json["forTheApprover"]![ValidateSample.Matters]!.AsObject();
        line.Should().HaveCount(9);
        line.Where(member => member.Value is null).Select(member => member.Key).Should().Equal(
            ["rulesDecidedAtLoad"], "a line whose member is renamed in its section would be null, and the sample has a stand-in for the check of the record rules");
    }
}
