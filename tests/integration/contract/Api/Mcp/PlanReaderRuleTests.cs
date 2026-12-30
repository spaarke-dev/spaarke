using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Signals;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.Domain.Signals;
using Xunit;
using static Sprk.Bff.Api.Tests.Domain.Signals.DecisionCapabilityFixtures;

namespace Sprk.Bff.Api.Tests.Api.Mcp;

/// <summary>
/// #4478: the values in a decision plan that follow the reader rule, through the REST route and the MCP plan tool alike. For a caller who is
/// not a resolved internal systemuser the budget's currency default is empty and is not worked out, and the changes that were not accepted
/// are not read: one constant line stands for them, on every item of a kind that can have them. When who the caller is cannot be read, an
/// item of such a kind has no plan (503). The plan itself is for a caller who can read the matter; the matter's budgets are not asked for
/// anyone else.
/// </summary>
public sealed class PlanReaderRuleTests
{
    private const string Marker = "ZQX4478";
    private const string ReviseBudgetPlan = """{"actions":["revise-budget"],"nextSteps":[]}""";
    private static readonly string PlanRoute = $"/api/v1/signals/{SignalId:D}/decision-plan";
    private static readonly Guid UnitId = Guid.Parse("44780000-0000-4000-8000-0000000000b1");
    private static readonly Guid CurrencyId = Guid.Parse("44780000-0000-4000-8000-0000000000c1");

    public static TheoryData<string> NarrowedCallers => new(CallerDouble.Narrowed);

    public static TheoryData<string> FailedLookups => new(CallerDouble.Faults);

    // ── the changes that were not accepted ───────────────────────────────────────────────────────────────────

    private static ScriptedWorkItemClaimHandler Claims(bool withEdits, bool kindCanHaveThem = true) =>
        new("sprk_matter")
        {
            Claims = new() { [MatterId] = new WorklistClaim(WorkItemClaimStates.Unclaimed) },
            CanHaveRefusedEdits = kindCanHaveThem,
            RefusedEdits = withEdits
                ? new WorkItemRefusedEditsRead(true, new DecisionPlanRefusedEdits(2, 1, [new DecisionPlanRefusedEdit(7, $"{Marker}_code", $"{Marker}.topic")]))
                : WorkItemRefusedEditsRead.None,
        };

    [Theory(DisplayName = "4478: an external or unresolved caller reads the one constant line, the same with and without such changes, and nothing is read")]
    [InlineData("external")]
    [InlineData("unresolved")]
    public async Task AnExternalOrUnresolvedCaller_IsGivenTheConstantLine_OnBothSurfaces(string caller)
    {
        var some = await PlansAsync(caller, Claims(withEdits: true));
        var none = await PlansAsync(caller, Claims(withEdits: false));

        foreach (var body in new[] { some.Route, some.Tool, none.Route, none.Tool })
        {
            body.Should().NotContain(Marker);
            var plan = JsonNode.Parse(body)!.AsObject();
            plan["refusedEditsNote"]!.GetValue<string>().Should().Be("Proposed changes that were not accepted are not listed here.");
            plan.ContainsKey("refusedEdits").Should().BeFalse("no count, index, code or topic");
        }

        some.Should().Be(none, "the answer does not depend on whether there are any");
    }

    [Theory(DisplayName = "4478: a lookup that fails makes the plan unavailable, with and without such changes, and nothing is read")]
    [MemberData(nameof(FailedLookups))]
    public async Task AFailedLookup_IsUnavailable_OnBothSurfaces(string caller)
    {
        foreach (var claims in new[] { Claims(withEdits: true), Claims(withEdits: false) })
        {
            await using var host = await PlanAndLookupHost.StartAsync(signalRead: SignalReadFor(new CallerDouble(caller)), claims: claims);

            var rest = await host.RestProblemAsync(PlanRoute);
            var tool = await host.CallAsync("spaarke_get_decision_plan", new { signalId = SignalId });

            rest.Status.Should().Be(HttpStatusCode.ServiceUnavailable);
            rest.Problem["reasonCode"]!.GetValue<string>().Should().Be(DecisionPlanEndpoints.AccessUnavailableReasonCode);
            tool.GetProperty("isError").GetBoolean().Should().BeTrue();
            tool.GetRawText().Should().Contain(DecisionPlanEndpoints.AccessUnavailableReasonCode);
            foreach (var body in new[] { rest.Problem.ToJsonString(), tool.GetRawText() })
                body.Should().NotContain(Marker).And.NotContain("refusedEdits").And.NotContain("not listed");
            claims.RefusedAsked.Should().BeEmpty("they are not read for a caller nobody could name");

            var lines = host.Logs.Entries.Where(e => e.Message.StartsWith("Decision plan:", StringComparison.Ordinal)).ToList();
            lines.Should().HaveCount(2, "one per read");
            var type = caller == "lookup-failed" ? nameof(InvalidOperationException) : nameof(TimeoutException);
            lines.Should().OnlyContain(l => l.Message == $"Decision plan: whether the caller is internal could not be read ({type}); answering 503.");
        }
    }

    [Fact(DisplayName = "4478: the caller's own cancellation passes through; a timeout nobody asked for makes the plan unavailable")]
    public async Task ACancelledLookup_PassesThrough_OnlyWhenTheCallerCancelled()
    {
        using var cancelled = new CancellationTokenSource();
        var claims = Claims(withEdits: true);

        var byTheCaller = () => PlanAsync(cancelled.Cancel, cancelled.Token);
        await byTheCaller.Should().ThrowAsync<OperationCanceledException>();

        var timedOut = await PlanAsync(() => throw new TaskCanceledException("scripted"), CancellationToken.None);
        timedOut.Outcome.Should().Be(DecisionPlanReadOutcome.AccessUnavailable);
        claims.RefusedAsked.Should().BeEmpty();

        Task<DecisionPlanReadResult> PlanAsync(Action onLookup, CancellationToken ct)
        {
            var (access, plans, users, _) = DecideSignalOnAMatter();
            return Capability(access, plans, Describer(), caller: users.Object, signalRead: SignalReadFor(new CallerDouble { OnLookup = onLookup }), claims: claims)
                .GetPlanAsync(SignedIn(), SignalId, ct);
        }
    }

    [Theory(DisplayName = "4478: a kind of item that cannot have such changes gets no line, asks nothing about the caller and does not fail with the lookup")]
    [InlineData("internal")]
    [MemberData(nameof(NarrowedCallers))]
    public async Task AKindThatCannotHaveThem_IsGivenThePlanWithNoLine(string caller)
    {
        var plans = await PlansAsync(caller, Claims(withEdits: true, kindCanHaveThem: false));

        plans.Route.Should().NotContain("refusedEdits").And.NotContain(Marker);
        plans.Tool.Should().NotContain("refusedEdits").And.NotContain(Marker);
    }

    [Fact(DisplayName = "4478 must-not-fire: an internal caller is given the changes, and no line")]
    public async Task AnInternalCaller_IsGivenTheChanges_OnBothSurfaces()
    {
        var plans = await PlansAsync("internal", Claims(withEdits: true));

        foreach (var body in new[] { plans.Route, plans.Tool })
        {
            var plan = JsonNode.Parse(body)!.AsObject();
            plan["refusedEdits"]!["count"]!.GetValue<int>().Should().Be(2);
            plan["refusedEdits"]!.ToJsonString().Should().Contain($"{Marker}_code").And.Contain($"{Marker}.topic");
            plan.ContainsKey("refusedEditsNote").Should().BeFalse();
        }
    }

    private static async Task<(string Route, string Tool)> PlansAsync(string caller, ScriptedWorkItemClaimHandler claims)
    {
        var who = new CallerDouble(caller);
        await using var host = await PlanAndLookupHost.StartAsync(signalRead: SignalReadFor(who), claims: claims);

        var rest = (await host.RestAsync(PlanRoute)).ToJsonString();
        who.Lookups.Should().Be(claims.CanHaveRefusedEdits ? 1 : 0, "one lookup for one plan read, and none when nothing depends on it");
        var tool = await host.CallAsync("spaarke_get_decision_plan", new { signalId = SignalId });

        if (caller == "internal" && claims.CanHaveRefusedEdits)
        {
            claims.RefusedAsked.Should().Equal(MatterId, MatterId);
        }
        else
        {
            tool.GetRawText().Should().NotContain(Marker);
            claims.RefusedAsked.Should().BeEmpty("they are not read for this caller, or for a kind that has none");
        }

        return (rest, JsonNode.Parse(tool.GetProperty("structuredContent").GetProperty("plan").GetRawText())!.ToJsonString());
    }

    // ── the budget's currency default ────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "4478: the currency default is an internal caller's; every caller has the same options")]
    [InlineData("internal")]
    [InlineData("external")]
    [InlineData("unresolved")]
    [InlineData("resolver-throws")]
    [InlineData("flag-read-throws")]
    [InlineData("lookup-failed")]
    public async Task TheCurrencyDefault_IsAnInternalCallersOnly_OnBothSurfaces(string caller)
    {
        var (sources, defaultReads) = CurrencySources();
        await using var host = await PlanAndLookupHost.StartAsync(ReviseBudgetPlan, signalRead: SignalReadFor(new CallerDouble(caller)), parameterSources: sources);
        host.Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync(new EntityCollection()); // no budget yet

        var rest = await host.RestAsync(PlanRoute);
        var tool = await host.CallAsync("spaarke_get_decision_plan", new { signalId = SignalId });

        foreach (var plan in new[] { rest, JsonNode.Parse(tool.GetProperty("structuredContent").GetProperty("plan").GetRawText())! })
        {
            var currency = plan["actions"]![0]!["parameters"]!.AsArray().Single(p => p!["code"]!.GetValue<string>() == "currency")!;
            currency["options"]!.AsArray().Select(o => o!["label"]!.GetValue<string>()).Should().Equal("Euro (EUR)", "US Dollar (USD)");
            if (caller == "internal")
                currency["defaultValue"]!.GetValue<string>().Should().Be(CurrencyId.ToString("D"));
            else
                currency["defaultValue"].Should().BeNull();
        }

        defaultReads().Should().Be(caller == "internal" ? 2 : 0, "a default that is not given is not worked out");
    }

    /// <summary>The real parameter sources over a matter whose business unit's currency is <see cref="CurrencyId"/>, and how often the
    /// default's reads (the matter's business unit, its currency) were made.</summary>
    private static (DecisionParameterSources Sources, Func<int> DefaultReads) CurrencySources()
    {
        var user = new Mock<IDataverseUserClient>();
        user.Setup(u => u.GetAsync(It.Is<string>(p => p.Contains("_owningbusinessunit_value")), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new { _owningbusinessunit_value = UnitId.ToString("D") })));
        user.Setup(u => u.GetAsync(It.Is<string>(p => !p.Contains("_owningbusinessunit_value")), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.ServiceError, "no option metadata here"));
        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync(new EntityCollection());
        entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "transactioncurrency"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<Entity>
            {
                Currency(CurrencyId, "Euro", "EUR"), Currency(Guid.Parse("44780000-0000-4000-8000-0000000000c2"), "US Dollar", "USD"),
            }));
        entities.Setup(e => e.RetrieveAsync("businessunit", UnitId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("businessunit", UnitId) { ["transactioncurrencyid"] = new EntityReference("transactioncurrency", CurrencyId) });
        var cache = new Mock<ITenantCache>();
        cache.Setup(c => c.GetAsync<DecisionParameterOption[]>(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DecisionParameterOption[]?)null); // nothing cached
        var options = new Mock<IOptionsMonitor<ExternalAccessOptions>>();
        options.SetupGet(o => o.CurrentValue).Returns(new ExternalAccessOptions());

        return (
            new DecisionParameterSources(user.Object, entities.Object, cache.Object, new ConfigurationBuilder().Build(), options.Object,
                NullLogger<DecisionParameterSources>.Instance),
            () => entities.Invocations.Count(i => i.Method.Name == nameof(IGenericEntityService.RetrieveAsync) && (string)i.Arguments[0] == "businessunit"));

        static Entity Currency(Guid id, string name, string iso) =>
            new("transactioncurrency", id) { ["currencyname"] = name, ["isocurrencycode"] = iso, ["statecode"] = new OptionSetValue(0) };
    }

    // ── create-budget in place of revise-budget ──────────────────────────────────────────────────────────────

    [Theory(DisplayName = "4478: whether the matter has a budget is asked only for a caller who can read the matter")]
    [InlineData("internal")]
    [InlineData("external")]
    [InlineData("unresolved")]
    [InlineData("lookup-failed")]
    public async Task TheMattersBudgets_AreAsked_OnlyForACallerWhoCanReadTheMatter(string caller)
    {
        await using (var refused = await PlanAndLookupHost.StartAsync(ReviseBudgetPlan, matterReadable: false, signalRead: SignalReadFor(new CallerDouble(caller))))
        {
            refused.Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync(new EntityCollection());

            var rest = await refused.RestProblemAsync(PlanRoute);
            var tool = await refused.CallAsync("spaarke_get_decision_plan", new { signalId = SignalId });

            rest.Status.Should().Be(HttpStatusCode.NotFound);
            tool.GetProperty("isError").GetBoolean().Should().BeTrue();
            foreach (var body in new[] { rest.Problem.ToJsonString(), tool.GetRawText() })
                body.Should().NotContain("create-budget").And.NotContain("revise-budget");
            BudgetQuestions(refused).Should().Be(0);
        }

        // The control: the same Signal on a matter this caller can read. The question is asked, and Create budget is offered.
        await using var allowed = await PlanAndLookupHost.StartAsync(ReviseBudgetPlan, signalRead: SignalReadFor(new CallerDouble(caller)));
        allowed.Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync(new EntityCollection());

        (await allowed.RestAsync(PlanRoute))["actions"]!.AsArray().Select(a => a!["code"]!.GetValue<string>()).Should().Equal("create-budget");
        BudgetQuestions(allowed).Should().Be(1);

        static int BudgetQuestions(PlanAndLookupHost host) =>
            host.Entities.Invocations.Count(i => i.Method.Name == nameof(IGenericEntityService.RetrieveMultipleAsync));
    }
}
