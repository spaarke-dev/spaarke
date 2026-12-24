using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Domain.Signals;
using Xunit;
using static Sprk.Bff.Api.Tests.Domain.Signals.DecisionCapabilityFixtures;

namespace Sprk.Bff.Api.Tests.Api.Mcp;

/// <summary>
/// #4478: the decision plan's <c>ruleDescription</c> is for a resolved internal systemuser. Any other caller (external, unresolved, or a
/// lookup that failed) is given the plan with a null description and nothing is read to build one, through the REST route and the MCP plan
/// tool alike; the rest of the plan does not change.
/// </summary>
public sealed class PlanRuleDescriptionReaderTests
{
    private const string Marker = "ZQX4478 category";
    private static readonly string PlanRoute = $"/api/v1/signals/{SignalId:D}/decision-plan";

    public static TheoryData<string> NarrowedCallers => new(CallerDouble.Narrowed);

    [Theory]
    [MemberData(nameof(NarrowedCallers))]
    public async Task ANarrowedCaller_IsGivenThePlanWithNoDescription_OnBothSurfaces(string caller)
    {
        var expected = await PlanWithoutDescriptionAsync();
        var who = new CallerDouble(caller);
        var (describer, reads) = MarkedDescriber();
        await using var host = await PlanAndLookupHost.StartAsync(ruleBody: RuleBody(), describer: describer, signalRead: SignalReadFor(who));

        var rest = await host.RestAsync(PlanRoute);
        who.Lookups.Should().Be(1, "one lookup for one plan read");
        var tool = await host.CallAsync("spaarke_get_decision_plan", new { signalId = SignalId });

        tool.GetRawText().Should().NotContain(Marker);
        var toolPlan = JsonNode.Parse(tool.GetProperty("structuredContent").GetProperty("plan").GetRawText())!;
        foreach (var plan in new[] { rest, toolPlan })
        {
            plan.AsObject().ContainsKey("ruleDescription").Should().BeTrue("the member stays, as for a rule that cannot be described");
            plan["ruleDescription"].Should().BeNull();
            plan.ToJsonString().Should().NotContain(Marker);
            WithoutDescription(plan).Should().Be(expected, "nothing else in the plan depends on who reads it");
        }

        reads.Should().BeEmpty("a description that is not returned is not built");
    }

    [Fact]
    public async Task AnInternalCaller_IsGivenTheDescription_OnBothSurfaces()
    {
        var who = new CallerDouble();
        var (describer, reads) = MarkedDescriber();
        var described = (await describer.DescribeAsync(RuleBody(), CancellationToken.None)).Description;
        var today = JsonSerializer.Serialize(described, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        reads.Clear();
        await using var host = await PlanAndLookupHost.StartAsync(ruleBody: RuleBody(), describer: describer, signalRead: SignalReadFor(who));

        var rest = await host.RestAsync(PlanRoute);
        var tool = await host.CallAsync("spaarke_get_decision_plan", new { signalId = SignalId });

        rest["ruleDescription"]!.ToJsonString().Should().Contain(Marker);
        JsonNode.DeepEquals(rest["ruleDescription"], JsonNode.Parse(today)).Should().BeTrue("the describer's own answer, whole");
        var toolPlan = JsonNode.Parse(tool.GetProperty("structuredContent").GetProperty("plan").GetRawText());
        JsonNode.DeepEquals(toolPlan, rest).Should().BeTrue("the tool's plan is the REST plan");
        reads.Should().NotBeEmpty();
    }

    [Fact]
    public async Task AVersionWithNoRuleBody_AsksNothingAboutTheCaller()
    {
        var who = new CallerDouble("external");
        await using var host = await PlanAndLookupHost.StartAsync(signalRead: SignalReadFor(who));

        (await host.RestAsync(PlanRoute))["ruleDescription"].Should().BeNull();

        who.Lookups.Should().Be(0, "there is nothing to withhold");
    }

    /// <summary>The internal caller's plan, less its description.</summary>
    private static async Task<string> PlanWithoutDescriptionAsync()
    {
        await using var host = await PlanAndLookupHost.StartAsync(
            ruleBody: RuleBody(), describer: MarkedDescriber().Describer, signalRead: SignalReadFor(new CallerDouble()));
        return WithoutDescription(await host.RestAsync(PlanRoute));
    }

    private static string WithoutDescription(JsonNode plan)
    {
        var copy = plan.DeepClone().AsObject();
        copy.Remove("ruleDescription");
        return copy.ToJsonString();
    }

    /// <summary>The real describer over reference rows that are all named <see cref="Marker"/>, and every read it makes.</summary>
    private static (RuleBodyDescriber Describer, List<QueryExpression> Reads) MarkedDescriber()
    {
        var reads = new List<QueryExpression>();
        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) =>
            {
                reads.Add(query);
                var ids = query.Criteria.Conditions.SelectMany(c => c.Values).Select(v => Guid.TryParse(v?.ToString(), out var id) ? id : Guid.Empty);
                return Task.FromResult(new EntityCollection(
                    [.. ids.Where(id => id != Guid.Empty).Select(id => new Entity(query.EntityName, id) { ["sprk_name"] = Marker })]));
            });
        var schema = new RuleBodySchemaValidator();
        var validator = new PolicyVersionValidator(schema, new PredicateCompiler(schema, TimeProvider.System), NullLogger<PolicyVersionValidator>.Instance);
        return (new RuleBodyDescriber(validator, entities.Object, NullLogger<RuleBodyDescriber>.Instance), reads);
    }

    /// <summary>The shipped Path B rule: two clauses, the first naming its categories.</summary>
    private static string RuleBody()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "server", "api", "Sprk.Bff.Api", "Program.cs")))
        {
            dir = dir.Parent;
        }

        return File.ReadAllText(Path.Combine(dir!.FullName, "tests", "fixtures", "signals", "pathb-existence.rulebody.json"));
    }
}
